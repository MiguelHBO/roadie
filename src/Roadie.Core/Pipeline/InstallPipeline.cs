using System.Collections.Concurrent;
using System.Text.Json;
using Roadie.Core.Conversion;
using Roadie.Core.Data;
using Roadie.Core.Formats;
using Roadie.Core.Library;
using Roadie.Core.Settings;

namespace Roadie.Core.Pipeline;

/// <summary>
/// Pipeline de instalação (seção 8): download → análise → extração → conversão → validação → duplicatas → instalação.
/// Cada etapa grava um marcador no staging, então um job retomado ou repetido não refaz o que já terminou.
/// </summary>
public sealed class InstallPipeline : IDisposable
{
    public const string SubfolderStore = "RhythmVerse";
    public const string SubfolderStoreCon = "RhythmVerse (CON)";
    public const string SubfolderPeers = "Amigos";
    public const string SubfolderImported = "Importadas";

    private const string AnalysisMarker = "analysis.json";
    private const string ConversionMarker = "result.json";

    private readonly AppPaths _paths;
    private readonly SettingsStore _settings;
    private readonly JobStore _jobStore;
    private readonly LibraryService _library;
    private readonly OriginalsStore _originals;
    private readonly IConversionEngine _engine;
    private readonly ITrash _trash;
    private readonly ExtractionLimits _limits;
    private readonly SemaphoreSlim _conversionSlots;
    private readonly SemaphoreSlim _installLock = new(1, 1);
    private readonly ConcurrentDictionary<string, InstallJob> _jobs = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastProgressSave = new();

    public InstallPipeline(AppPaths paths, SettingsStore settings, JobStore jobStore, LibraryService library,
        OriginalsStore originals, IConversionEngine engine, ITrash trash, ExtractionLimits? limits = null)
    {
        _paths = paths;
        _settings = settings;
        _jobStore = jobStore;
        _library = library;
        _originals = originals;
        _engine = engine;
        _trash = trash;
        _limits = limits ?? ExtractionLimits.Default;
        _conversionSlots = new SemaphoreSlim(Math.Clamp(settings.Current.MaxParallelConversions, 1, 8));
        foreach (var job in jobStore.LoadRecent(300)) _jobs[job.Id] = job;
    }

    /// <summary>Qualquer mudança em um job (estado, progresso, decisão). Pode vir de outra thread.</summary>
    public event Action<InstallJob>? JobChanged;

    /// <summary>Um job chegou a um estado final (para notificação, RF-INS-014).</summary>
    public event Action<InstallJob>? JobFinished;

    public IReadOnlyList<InstallJob> Jobs => _jobs.Values.OrderByDescending(j => j.CreatedAt).ToList();

    public InstallJob? Get(string id) => _jobs.TryGetValue(id, out var job) ? job : null;

    // ---------------------------------------------------------------- entrada de jobs

    /// <summary>Cria o job de um download (Loja ou amigo). O arquivo deve ser gravado em <see cref="InstallJob.DownloadPath"/>.</summary>
    public InstallJob BeginDownload(JobSource source, string fileName, string? sourceUrl = null, string? pageUrl = null,
        string? peerName = null, string? peerContentId = null, long? totalBytes = null)
    {
        var job = new InstallJob
        {
            Source = source,
            OriginalName = fileName,
            SourceUrl = sourceUrl,
            PageUrl = pageUrl,
            PeerName = peerName,
            PeerContentId = peerContentId,
            TotalBytes = totalBytes,
            State = JobState.Downloading,
            Stage = "Baixando",
        };
        var downloadDir = Path.Combine(_paths.JobStaging(job.Id), "download");
        Directory.CreateDirectory(downloadDir);
        job.DownloadPath = Path.Combine(downloadDir, SafeNames.Sanitize(fileName));
        job.StagingPath = _paths.JobStaging(job.Id);
        Track(job, "info", $"Download iniciado: {fileName}");
        return job;
    }

    public void ReportDownloadProgress(string jobId, long received, long? total)
    {
        if (Get(jobId) is not { State: JobState.Downloading } job) return;
        job.BytesReceived = received;
        if (total is > 0) job.TotalBytes = total;
        job.Progress = job.TotalBytes is > 0 ? Math.Clamp(received / (double)job.TotalBytes.Value, 0, 1) : 0;
        Touch(job, persist: false);
    }

    public void CompleteDownload(string jobId)
    {
        if (Get(jobId) is not { State: JobState.Downloading } job) return;
        job.Progress = 1;
        Track(job, "info", "Download concluído.");
        Start(job);
    }

    public void FailDownload(string jobId, string? reason, bool cancelled = false)
    {
        if (Get(jobId) is not { State: JobState.Downloading } job) return;
        if (cancelled)
        {
            Finish(job, JobState.Cancelled, null, "Download cancelado.");
            LibraryInstaller.TryDelete(job.StagingPath);
        }
        else
        {
            Finish(job, JobState.Failed, "DOWNLOAD_FAILED", reason ?? ConversionErrors.Describe("DOWNLOAD_FAILED"));
        }
    }

    /// <summary>Importação manual ou pela pasta monitorada: o arquivo do usuário é copiado, nunca movido.</summary>
    public InstallJob Import(string path, JobSource source = JobSource.Import)
    {
        var full = Path.GetFullPath(path);
        var job = new InstallJob
        {
            Source = source,
            OriginalName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)),
            DownloadPath = full,
            State = JobState.Analyzing,
            Stage = "Na fila",
        };
        job.StagingPath = _paths.JobStaging(job.Id);
        Track(job, "info", $"Importação de {full}");
        Start(job);
        return job;
    }

    // ---------------------------------------------------------------- ações do usuário

    public void Resolve(string jobId, string optionId)
    {
        if (Get(jobId) is not { State: JobState.AwaitingDecision, Decision: { } decision } job) return;
        if (!decision.Options.Any(o => o.Id == optionId)) throw new ArgumentException("Opção inválida.", nameof(optionId));
        job.Decisions[decision.Key] = optionId;
        job.Decision = null;
        Track(job, "info", $"Decisão: {decision.Message} → {decision.Options.First(o => o.Id == optionId).Label}");
        Start(job);
    }

    /// <summary>Tenta de novo; com <paramref name="forcedMode"/> = KeepCon instala o CON sem converter (RF-CNV-010).</summary>
    public void Retry(string jobId, InstallMode? forcedMode = null)
    {
        if (Get(jobId) is not { } job || _running.ContainsKey(jobId)) return;
        if (job.State is JobState.Installed or JobState.Downloading) return;
        if (!File.Exists(job.DownloadPath) && !Directory.Exists(job.DownloadPath))
        {
            Finish(job, JobState.Failed, "DOWNLOAD_FAILED", "O arquivo original não existe mais. Baixe ou importe de novo.");
            return;
        }
        if (forcedMode is not null) job.ForcedMode = forcedMode;
        job.ErrorCode = null;
        job.ErrorMessage = null;
        job.Results.Clear();
        job.Warnings.Clear();
        job.FinishedAt = null;
        job.CanInstallAsCon = false;
        // Conversões que falharam são refeitas; as concluídas continuam valendo.
        var convertDir = Path.Combine(job.StagingPath, "convert");
        if (Directory.Exists(convertDir))
        {
            foreach (var dir in Directory.GetDirectories(convertDir))
            {
                var marker = Path.Combine(dir, ConversionMarker);
                if (!File.Exists(marker) || ReadJson<ConversionResult>(marker) is not { Success: true })
                    LibraryInstaller.TryDelete(dir);
            }
        }
        Track(job, "info", forcedMode == InstallMode.KeepCon ? "Nova tentativa: instalar como CON." : "Nova tentativa.");
        Start(job);
    }

    public void Cancel(string jobId)
    {
        if (Get(jobId) is not { } job || job.IsTerminal) return;
        if (_running.TryGetValue(jobId, out var cts)) cts.Cancel();
        else
        {
            Finish(job, JobState.Cancelled, null, "Cancelado.");
            LibraryInstaller.TryDelete(job.StagingPath);
        }
    }

    public void Remove(string jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var job)) return;
        if (!job.IsTerminal && job.State != JobState.AwaitingDecision) return;
        _jobs.TryRemove(jobId, out _);
        _jobStore.Delete(jobId);
        LibraryInstaller.TryDelete(job.StagingPath);
    }

    /// <summary>Na abertura do launcher: retoma jobs interrompidos (RF-INS-008).</summary>
    public void ResumeInterrupted()
    {
        foreach (var job in _jobs.Values.Where(j => !j.IsTerminal).ToList())
        {
            switch (job.State)
            {
                case JobState.Downloading:
                    Finish(job, JobState.Failed, "DOWNLOAD_INTERRUPTED", ConversionErrors.Describe("DOWNLOAD_INTERRUPTED"));
                    break;
                case JobState.AwaitingDecision:
                    break;
                default:
                    Track(job, "info", "Retomando após reinício.");
                    Start(job);
                    break;
            }
        }
    }

    /// <summary>Apaga staging de jobs concluídos e, após 7 dias, de jobs com erro (RF-INS-013).</summary>
    public int CleanupStaging(TimeSpan? failedRetention = null)
    {
        var retention = failedRetention ?? TimeSpan.FromDays(7);
        int removed = 0;
        if (!Directory.Exists(_paths.Staging)) return 0;
        foreach (var dir in Directory.GetDirectories(_paths.Staging))
        {
            var id = Path.GetFileName(dir);
            var job = Get(id) ?? _jobStore.Load(id);
            bool delete = job switch
            {
                null => Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow - retention,
                { State: JobState.Installed or JobState.Skipped or JobState.Cancelled } => true,
                { IsTerminal: true } j => (j.FinishedAt ?? j.UpdatedAt) < DateTime.UtcNow - retention,
                _ => false,
            };
            if (!delete || _running.ContainsKey(id)) continue;
            LibraryInstaller.TryDelete(dir);
            removed++;
        }
        return removed;
    }

    /// <summary>Aplica a política "manter por 30 dias" aos originais guardados.</summary>
    public int PurgeExpiredOriginals()
    {
        int removed = 0;
        foreach (var (id, path) in _originals.Expired(DateTime.UtcNow))
        {
            LibraryInstaller.TryDelete(path);
            _originals.Remove(id);
            removed++;
        }
        return removed;
    }

    // ---------------------------------------------------------------- execução

    private void Start(InstallJob job)
    {
        var cts = new CancellationTokenSource();
        if (!_running.TryAdd(job.Id, cts))
        {
            cts.Dispose();
            return;
        }
        job.State = JobState.Analyzing;
        job.Stage = "Na fila";
        Touch(job);
        _ = Task.Run(async () =>
        {
            try
            {
                await ProcessAsync(job, cts.Token);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                Finish(job, JobState.Cancelled, null, "Cancelado.");
                LibraryInstaller.TryDelete(job.StagingPath);
            }
            catch (PipelineException ex)
            {
                Finish(job, JobState.Failed, ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Job {Id} falhou", job.Id);
                Finish(job, JobState.Failed, "INTERNAL_ERROR", ex.Message);
            }
            finally
            {
                _running.TryRemove(job.Id, out _);
                cts.Dispose();
            }
        });
    }

    /// <summary>Espera o job terminar ou parar numa decisão (para testes e para a fila de importação em lote).</summary>
    public async Task WaitIdleAsync(string jobId, TimeSpan? timeout = null)
    {
        var limit = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(5));
        while (_running.ContainsKey(jobId))
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException();
            await Task.Delay(25);
        }
    }

    private sealed record PlannedUnit(SongUnit Unit, string Subfolder, bool FromStaging, string Origin);

    private sealed record ReadyUnit(PlannedUnit Plan, SongMeta Meta, string ContentId, string? LogicalKey);

    private async Task ProcessAsync(InstallJob job, CancellationToken ct)
    {
        var settings = _settings.Current;
        Directory.CreateDirectory(job.StagingPath);

        // 1. Análise (e extração).
        var analysis = Analyze(job, ct);
        job.DetectedType = analysis.DetectedType;
        job.DangerousFiles = analysis.DangerousFiles.Distinct().ToList();
        foreach (var w in analysis.Warnings) AddWarning(job, w);

        switch (analysis.Outcome)
        {
            case AnalysisOutcome.Quarantine:
                Quarantine(job);
                Finish(job, JobState.Quarantined, "DANGEROUS_CONTENT", analysis.Message);
                return;
            case AnalysisOutcome.Unsupported:
                Finish(job, JobState.Unsupported, ConversionErrors.UnsupportedFormat, analysis.Message);
                return;
            case AnalysisOutcome.NoSongs:
                Finish(job, JobState.Unsupported, "NO_SONGS_FOUND", analysis.Message);
                return;
        }

        if (job.DangerousFiles.Count > 0)
        {
            if (!Ask(job, DecisionKind.Quarantine, "quarantine",
                    $"O arquivo tinha {job.DangerousFiles.Count} executável(is) ou script(s), que foram descartados e nunca serão executados. Instalar só as músicas encontradas?",
                    [new("install", "Instalar só as músicas"), new("cancel", "Cancelar")], out var quarantineAnswer))
                return;
            if (quarantineAnswer == "cancel")
            {
                Finish(job, JobState.Cancelled, null, "Cancelado após aviso de conteúdo suspeito.");
                LibraryInstaller.TryDelete(job.StagingPath);
                return;
            }
        }

        // 2. Modo para pacotes de console.
        var consoleUnits = analysis.Units.Where(u => u.Kind is SongKind.Con or SongKind.ExCon).ToList();
        var mode = job.Source == JobSource.Peer ? InstallMode.KeepCon : job.ForcedMode ?? settings.InstallMode;
        if (consoleUnits.Count > 0 && mode == InstallMode.Ask)
        {
            if (!Ask(job, DecisionKind.ChooseMode, "mode",
                    consoleUnits.Count == 1
                        ? "Este é um pacote de Xbox 360 (CON). Como instalar?"
                        : $"Foram encontrados {consoleUnits.Count} pacotes de Xbox 360 (CON). Como instalar?",
                    [new("convert", "Converter para o formato de PC (recomendado)"), new("keepcon", "Manter como CON")],
                    out var modeAnswer))
                return;
            mode = modeAnswer == "keepcon" ? InstallMode.KeepCon : InstallMode.Convert;
        }
        job.CanInstallAsCon = consoleUnits.Count > 0 && mode == InstallMode.Convert && job.Source != JobSource.Peer;

        // 3. Conversão.
        var plans = new List<PlannedUnit>();
        bool inStaging = job.Source is JobSource.Store or JobSource.Peer;
        foreach (var unit in analysis.Units.Where(u => u.Kind is SongKind.Folder or SongKind.Sng))
        {
            bool fromStaging = inStaging || IsUnder(unit.Path, job.StagingPath);
            plans.Add(new PlannedUnit(unit, SubfolderFor(job.Source, converted: false, unit.Kind), fromStaging, unit.Path));
        }

        if (mode == InstallMode.KeepCon)
        {
            foreach (var unit in consoleUnits)
            {
                var (total, encrypted) = InspectAudio(unit);
                if (total == 0)
                {
                    AddResult(job, unit.Path, null, null, "failed", ConversionErrors.CorruptPackage, ConversionErrors.Describe(ConversionErrors.CorruptPackage));
                    continue;
                }
                if (encrypted == total)
                {
                    AddResult(job, unit.Path, null, null, "failed", ConversionErrors.EncryptedAudio, ConversionErrors.Describe(ConversionErrors.EncryptedAudio));
                    continue;
                }
                if (encrypted > 0) AddWarning(job, $"{encrypted} de {total} músicas de {Path.GetFileName(unit.Path)} têm áudio criptografado e não aparecerão no YARG.");
                bool fromStaging = inStaging || IsUnder(unit.Path, job.StagingPath);
                plans.Add(new PlannedUnit(unit, SubfolderFor(job.Source, converted: false, unit.Kind), fromStaging, unit.Path));
            }
        }
        else
        {
            var converted = await ConvertAllAsync(job, consoleUnits, settings, ct);
            plans.AddRange(converted);
        }

        // 4. Validação.
        SetState(job, JobState.Validating, "Validando");
        var ready = new List<ReadyUnit>();
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            var meta = SongMetadataReader.Read(plan.Unit);
            bool consoleKept = plan.Unit.Kind is SongKind.Con or SongKind.ExCon;
            if (!meta.IsValid && !(consoleKept && meta.Songs.Count > 0))
            {
                AddResult(job, plan.Origin, meta.Title, meta.Artist, "failed", "INVALID_SONG", meta.Problem ?? ConversionErrors.Describe("INVALID_SONG"));
                continue;
            }
            var hashed = _library.Hasher.HashUnit(plan.Unit.Path, plan.Unit.Kind, ct);
            ready.Add(new ReadyUnit(plan, meta, hashed.ContentId, LogicalKey.From(meta.Artist, meta.Title, meta.Charter)));
        }

        // 5. Duplicatas (todas as perguntas antes de qualquer instalação).
        var toInstall = new List<(ReadyUnit Unit, SongRecord? Replace)>();
        foreach (var unit in ready)
        {
            var exact = _library.FindByContentId(unit.ContentId);
            if (exact.Count > 0)
            {
                if (job.Source == JobSource.Peer)
                {
                    AddResult(job, unit.Plan.Origin, unit.Meta.Title, unit.Meta.Artist, "skipped", null, "Já está na biblioteca.", exact[0].Id);
                    continue;
                }
                if (!Ask(job, DecisionKind.Duplicate, "dup:" + unit.ContentId,
                        $"\"{Display(unit.Meta)}\" já está na biblioteca, com conteúdo idêntico ({exact[0].Path}).",
                        [new("skip", "Ignorar (recomendado)"), new("install", "Instalar mesmo assim")], out var dupAnswer))
                    return;
                if (dupAnswer == "skip")
                {
                    AddResult(job, unit.Plan.Origin, unit.Meta.Title, unit.Meta.Artist, "skipped", null, "Já está na biblioteca.", exact[0].Id);
                    continue;
                }
                toInstall.Add((unit, null));
                continue;
            }

            var probable = _library.FindByLogicalKey(unit.LogicalKey);
            if (probable.Count > 0)
            {
                var other = probable[0];
                bool canReplace = other.Root is not null && IsManaged(other.Path, settings);
                var options = new List<DecisionOption> { new("keep-both", "Instalar e manter as duas") };
                if (canReplace) options.Add(new("replace", "Substituir a existente (vai para a Lixeira)"));
                options.Add(new("skip", "Não instalar"));
                if (!Ask(job, DecisionKind.ProbableDuplicate, "prob:" + unit.ContentId,
                        $"Parece que \"{Display(unit.Meta)}\" já está na biblioteca em outra versão ({other.FormatLabel}, {other.Path}).",
                        options, out var probAnswer))
                    return;
                if (probAnswer == "skip")
                {
                    AddResult(job, unit.Plan.Origin, unit.Meta.Title, unit.Meta.Artist, "skipped", null, "Ignorada: já existe outra versão.", other.Id);
                    continue;
                }
                toInstall.Add((unit, probAnswer == "replace" ? other : null));
                continue;
            }

            toInstall.Add((unit, null));
        }

        // 6. Instalação (uma por vez na biblioteca).
        if (toInstall.Count > 0)
        {
            var libraryRoot = settings.LibraryRoot;
            if (string.IsNullOrWhiteSpace(libraryRoot))
                throw new PipelineException("LIBRARY_NOT_CONFIGURED", ConversionErrors.Describe("LIBRARY_NOT_CONFIGURED"));

            await _installLock.WaitAsync(ct);
            try
            {
                SetState(job, JobState.Installing, "Instalando");
                int done = 0;
                foreach (var (unit, replace) in toInstall)
                {
                    ct.ThrowIfCancellationRequested();
                    InstallOne(job, unit, replace, libraryRoot, ct);
                    job.Progress = ++done / (double)toInstall.Count;
                    Touch(job);
                }
            }
            finally
            {
                _installLock.Release();
            }
        }

        // 7. Original e conclusão.
        HandleOriginal(job, settings);

        var installed = job.Results.Count(r => r.Action is "installed" or "replaced");
        var failed = job.Results.Where(r => r.Action == "failed").ToList();
        if (installed > 0)
        {
            Finish(job, JobState.Installed, failed.Count > 0 ? failed[0].ErrorCode : null,
                failed.Count > 0 ? $"{failed.Count} música(s) não puderam ser instaladas." : null);
        }
        else if (failed.Count == 0)
        {
            Finish(job, JobState.Skipped, null, "Nada novo para instalar.");
        }
        else
        {
            Finish(job, JobState.Failed, failed[0].ErrorCode, failed[0].Message);
        }

        // O staging é sempre do launcher (importações apontam para fora dele); com falhas, fica para diagnóstico.
        if (failed.Count == 0) LibraryInstaller.TryDelete(job.StagingPath);
    }

    private AnalysisResult Analyze(InstallJob job, CancellationToken ct)
    {
        var marker = Path.Combine(job.StagingPath, AnalysisMarker);
        if (File.Exists(marker) && ReadJson<AnalysisSnapshot>(marker) is { } snapshot && snapshot.Units.All(u => Exists(u.Path)))
            return snapshot.ToResult();

        if (!File.Exists(job.DownloadPath) && !Directory.Exists(job.DownloadPath))
            throw new PipelineException("DOWNLOAD_FAILED", "O arquivo não foi encontrado.");

        SetState(job, JobState.Analyzing, "Analisando");
        EnsureFreeSpace(job);
        var extractDir = Path.Combine(job.StagingPath, "extract");
        LibraryInstaller.TryDelete(extractDir);

        bool isArchive = File.Exists(job.DownloadPath) && FileSignature.IsArchive(FileSignature.Detect(job.DownloadPath));
        if (isArchive) SetState(job, JobState.Extracting, "Extraindo");
        var progress = new Progress<double>(p => { job.Progress = p; Touch(job, persist: false); });
        var result = Analyzer.Analyze(job.DownloadPath, extractDir, _limits, progress, ct);

        WriteJson(marker, AnalysisSnapshot.From(result));
        foreach (var unit in result.Units)
            Track(job, "info", $"Encontrado: {unit.Kind} {Path.GetFileName(unit.Path)}");
        return result;
    }

    private async Task<List<PlannedUnit>> ConvertAllAsync(InstallJob job, List<SongUnit> units, AppSettings settings, CancellationToken ct)
    {
        var plans = new List<PlannedUnit>();
        if (units.Count == 0) return plans;
        var options = new ConversionOptions
        {
            AudioMode = settings.AudioMode,
            AudioQuality = Math.Clamp(settings.AudioQuality, 1, 10),
            WriteHopoThreshold = settings.WriteHopoThreshold,
            UseSubgenre = settings.UseSubgenre,
        };

        var tasks = units.Select(async (unit, index) =>
        {
            var outDir = Path.Combine(job.StagingPath, "convert", index.ToString());
            var marker = Path.Combine(outDir, ConversionMarker);
            ConversionResult? result = File.Exists(marker) ? ReadJson<ConversionResult>(marker) : null;
            if (result is null || result.Songs.Any(s => s.Success && !Directory.Exists(s.OutputPath)))
            {
                var (total, encrypted) = InspectAudio(unit);
                if (total > 0 && encrypted == total)
                    return (unit, ConversionResult.Fail(_engine.Name, _engine.Version, ConversionErrors.EncryptedAudio));

                await _conversionSlots.WaitAsync(ct);
                try
                {
                    LibraryInstaller.TryDelete(outDir);
                    Directory.CreateDirectory(outDir);
                    SetState(job, JobState.Converting, units.Count == 1 ? "Convertendo" : $"Convertendo ({index + 1}/{units.Count})");
                    var events = new Progress<ConversionEvent>(e => OnConversionEvent(job, e, index, units.Count));
                    result = await _engine.ConvertAsync(new ConversionRequest
                    {
                        Input = unit.Path,
                        OutputDir = outDir,
                        Options = options,
                        JobId = job.Id,
                    }, events, ct);
                }
                finally
                {
                    _conversionSlots.Release();
                }
                // Só grava o marcador quando o motor chegou ao fim; timeout/crash são refeitos numa nova tentativa.
                if (result.ErrorCode is not (ConversionErrors.Timeout or ConversionErrors.EngineCrash or ConversionErrors.EngineMissing))
                    WriteJson(marker, result);
            }
            return (unit, result);
        }).ToList();

        foreach (var (unit, result) in await Task.WhenAll(tasks))
        {
            job.Engine = result.Engine;
            job.EngineVersion = result.EngineVersion;
            if (result.ErrorCode is not null && result.Songs.Count == 0)
            {
                Track(job, "error", $"Conversão de {Path.GetFileName(unit.Path)}: {result.ErrorCode} {result.Message}");
                AddResult(job, unit.Path, null, null, "failed", result.ErrorCode, result.Message ?? ConversionErrors.Describe(result.ErrorCode));
                if (result.ErrorCode == ConversionErrors.EncryptedAudio) job.CanInstallAsCon = false;
                continue;
            }
            foreach (var song in result.Songs)
            {
                if (song.Success)
                {
                    foreach (var w in song.Warnings) AddWarning(job, $"{song.Title}: {w}");
                    plans.Add(new PlannedUnit(new SongUnit(song.OutputPath!, SongKind.Folder),
                        SubfolderFor(job.Source, converted: true, SongKind.Folder), FromStaging: true, unit.Path));
                }
                else
                {
                    AddResult(job, unit.Path, song.Title, song.Artist, "failed", song.ErrorCode, song.Message ?? ConversionErrors.Describe(song.ErrorCode));
                }
            }
        }
        return plans;
    }

    private void OnConversionEvent(InstallJob job, ConversionEvent e, int index, int count)
    {
        switch (e.Type)
        {
            case ConversionEventType.Progress when e.Progress is { } p:
                job.Progress = (index + Math.Clamp(p, 0, 1)) / count;
                if (e.Stage is not null) job.Stage = count == 1 ? e.Stage : $"{e.Stage} ({index + 1}/{count})";
                Touch(job, persist: false);
                break;
            case ConversionEventType.Log when e.Message is not null:
                _jobStore.AddEvent(job.Id, e.Level ?? "info", e.Message);
                break;
        }
    }

    private void InstallOne(InstallJob job, ReadyUnit unit, SongRecord? replace, string libraryRoot, CancellationToken ct)
    {
        var plan = unit.Plan;
        var parent = Path.Combine(libraryRoot, plan.Subfolder);
        Directory.CreateDirectory(parent);
        var target = SafeNames.UniquePath(parent, TargetName(plan.Unit, unit.Meta));
        // ex-CON mantém a estrutura "<pacote>\songs\songs.dta", que o YARG e o scanner reconhecem.
        string? exConContainer = null;
        if (plan.Unit.Kind == SongKind.ExCon)
        {
            exConContainer = target;
            Directory.CreateDirectory(exConContainer);
            target = Path.Combine(exConContainer, "songs");
        }
        string final;
        try
        {
            final = LibraryInstaller.Install(plan.Unit.Path, target, move: plan.FromStaging, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (exConContainer is not null) LibraryInstaller.TryDelete(exConContainer);
            if (ex is IOException io && IsDiskFull(io))
                throw new PipelineException(ConversionErrors.DiskFull, ConversionErrors.Describe(ConversionErrors.DiskFull), ex);
            AddResult(job, plan.Origin, unit.Meta.Title, unit.Meta.Artist, "failed", "INSTALL_FAILED", ex.Message);
            return;
        }

        var origin = job.Source switch
        {
            JobSource.Store => SongOrigin.RhythmVerse,
            JobSource.Peer => SongOrigin.Peer,
            _ => SongOrigin.Import,
        };
        var record = _library.IndexUnit(new SongUnit(final, plan.Unit.Kind), origin, root: libraryRoot,
            originUrl: job.PageUrl ?? job.SourceUrl, originPeer: job.PeerName, jobId: job.Id, installedAt: DateTime.UtcNow, ct: ct);

        string action = "installed";
        if (replace is not null)
        {
            try
            {
                _library.Remove(replace, _trash);
                action = "replaced";
            }
            catch (Exception ex)
            {
                AddWarning(job, $"A versão antiga não pôde ir para a Lixeira: {ex.Message}");
            }
        }
        AddResult(job, plan.Origin, record.Title, record.Artist, action, null, Path.GetRelativePath(libraryRoot, final), record.Id, final);
        Track(job, "info", $"Instalada em {Path.GetRelativePath(libraryRoot, final)}");
    }

    private void HandleOriginal(InstallJob job, AppSettings settings)
    {
        // Só downloads do launcher; arquivos importados pelo usuário nunca são tocados.
        if (job.Source != JobSource.Store || !File.Exists(job.DownloadPath)) return;
        if (job.Results.Any(r => r.Action == "failed")) return; // fica no staging para "tentar de novo"

        switch (settings.OriginalsPolicy)
        {
            case OriginalsPolicy.Discard:
                LibraryInstaller.TryDelete(job.DownloadPath);
                break;
            default:
                var folder = string.IsNullOrWhiteSpace(settings.OriginalsFolder) ? _paths.Originals : settings.OriginalsFolder;
                Directory.CreateDirectory(folder);
                var target = SafeNames.UniquePath(folder, Path.GetFileName(job.DownloadPath));
                try
                {
                    LibraryInstaller.Install(job.DownloadPath, target, move: true);
                    var size = new FileInfo(target).Length;
                    DateTime? keepUntil = settings.OriginalsPolicy == OriginalsPolicy.Keep30Days ? DateTime.UtcNow.AddDays(30) : null;
                    _originals.Add(job.Id, target, size, keepUntil);
                    Track(job, "info", $"Original guardado em {target}");
                }
                catch (Exception ex)
                {
                    AddWarning(job, $"Não foi possível guardar o original: {ex.Message}");
                }
                break;
        }
    }

    private void Quarantine(InstallJob job)
    {
        if (job.Source is JobSource.Import or JobSource.WatchedFolder) return; // arquivo do usuário: só avisamos
        if (!File.Exists(job.DownloadPath)) return;
        Directory.CreateDirectory(_paths.Quarantine);
        var target = SafeNames.UniquePath(_paths.Quarantine, Path.GetFileName(job.DownloadPath) + ".quarentena");
        try
        {
            Roadie.Core.IO.RetryingFileOps.MoveFile(job.DownloadPath, target);
            Track(job, "warn", $"Arquivo movido para a quarentena: {target}");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falha ao mover para a quarentena");
            LibraryInstaller.TryDelete(job.DownloadPath);
        }
    }

    // ---------------------------------------------------------------- utilitários

    /// <summary>Retorna true com a resposta se a decisão já foi tomada; senão, pausa o job e retorna false.</summary>
    private bool Ask(InstallJob job, DecisionKind kind, string key, string message, List<DecisionOption> options, out string answer)
    {
        if (job.Decisions.TryGetValue(key, out answer!)) return true;
        job.Decision = new PendingDecision { Kind = kind, Key = key, Message = message, Options = options };
        job.State = JobState.AwaitingDecision;
        job.Stage = "Aguardando sua decisão";
        Track(job, "info", "Aguardando decisão: " + message);
        answer = "";
        return false;
    }

    private void SetState(InstallJob job, JobState state, string stage)
    {
        job.State = state;
        job.Stage = stage;
        job.Progress = 0;
        Touch(job);
    }

    private void Finish(InstallJob job, JobState state, string? code, string? message)
    {
        job.State = state;
        job.ErrorCode = code;
        job.ErrorMessage = message;
        job.Stage = job.StateLabel;
        job.FinishedAt = DateTime.UtcNow;
        job.Decision = null;
        if (state is JobState.Installed or JobState.Skipped) job.Progress = 1;
        Track(job, state is JobState.Failed or JobState.Quarantined ? "error" : "info",
            $"{job.StateLabel}{(message is null ? "" : ": " + message)}");
        JobFinished?.Invoke(job);
    }

    private void Track(InstallJob job, string level, string message)
    {
        _jobs[job.Id] = job;
        _jobStore.AddEvent(job.Id, level, message);
        Touch(job);
    }

    private void Touch(InstallJob job, bool persist = true)
    {
        job.UpdatedAt = DateTime.UtcNow;
        if (persist || !_lastProgressSave.TryGetValue(job.Id, out var last) || DateTime.UtcNow - last > TimeSpan.FromSeconds(2))
        {
            _lastProgressSave[job.Id] = DateTime.UtcNow;
            try { _jobStore.Save(job); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Falha ao salvar o job {Id}", job.Id); }
        }
        JobChanged?.Invoke(job);
    }

    private static void AddWarning(InstallJob job, string warning)
    {
        if (!job.Warnings.Contains(warning)) job.Warnings.Add(warning);
    }

    private static void AddResult(InstallJob job, string key, string? title, string? artist, string action,
        string? code, string? message, long? songId = null, string? path = null)
    {
        job.Results.RemoveAll(r => r.Key == key && r.Title == title && r.Action == "failed" && action != "failed");
        job.Results.Add(new JobResultItem
        {
            Key = key, Title = title, Artist = artist, Action = action, ErrorCode = code, Message = message,
            SongId = songId, Path = path,
        });
    }

    public static string SubfolderFor(JobSource source, bool converted, SongKind kind) => source switch
    {
        JobSource.Store when !converted && kind is SongKind.Con or SongKind.ExCon => SubfolderStoreCon,
        JobSource.Store => SubfolderStore,
        JobSource.Peer => SubfolderPeers,
        _ => SubfolderImported,
    };

    public static string TargetName(SongUnit unit, SongMeta meta) => unit.Kind switch
    {
        SongKind.Folder => SafeNames.SongFolderName(meta.Artist, meta.Title, meta.Charter),
        SongKind.Sng => SafeNames.SongFolderName(meta.Artist, meta.Title, meta.Charter) + ".sng",
        SongKind.ExCon => SafeNames.Sanitize(Path.GetFileName(Path.GetDirectoryName(unit.Path.TrimEnd(Path.DirectorySeparatorChar)))),
        _ => SafeNames.Sanitize(Path.GetFileName(unit.Path)),
    };

    /// <summary>Quantas músicas do pacote existem e quantas têm o .mogg criptografado.</summary>
    public static (int Total, int Encrypted) InspectAudio(SongUnit unit)
    {
        var package = SongPackage.TryOpen(unit.Path);
        if (package is null) return (0, 0);
        try
        {
            var songs = package.ReadSongs();
            int encrypted = 0;
            foreach (var song in songs)
            {
                MoggHeader? header = null;
                try { header = SongPackage.ReadMoggHeader(package, song); } catch { /* ausente */ }
                if (header is { IsEncrypted: true }) encrypted++;
            }
            return (songs.Count, encrypted);
        }
        catch
        {
            return (0, 0);
        }
        finally
        {
            (package as IDisposable)?.Dispose();
        }
    }

    private void EnsureFreeSpace(InstallJob job)
    {
        try
        {
            long size = File.Exists(job.DownloadPath) ? new FileInfo(job.DownloadPath).Length : 0;
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(job.StagingPath))!);
            if (size > 0 && drive.AvailableFreeSpace < size * 3)
                throw new PipelineException(ConversionErrors.DiskFull,
                    $"Espaço insuficiente em {drive.Name}: são necessários cerca de {ArchiveExtractor.Bytes(size * 3)}.");
        }
        catch (ArgumentException) { /* unidade de rede: sem verificação */ }
    }

    private static bool IsDiskFull(IOException ex) => (ex.HResult & 0xFFFF) is 0x70 or 0x27;

    private bool IsManaged(string path, AppSettings settings) =>
        settings.LibraryRoot is { } root && LibraryService.IsUnder(path, root);

    private static bool IsUnder(string path, string root) => LibraryService.IsUnder(path, root);

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string Display(SongMeta meta) =>
        meta.Artist is null ? meta.Title ?? "Sem nome" : $"{meta.Artist} - {meta.Title}";

    private static T? ReadJson<T>(string path)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), ConversionJson.Options); }
        catch { return default; }
    }

    private static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, ConversionJson.Options));
        File.Move(temp, path, overwrite: true);
    }

    public void Dispose()
    {
        foreach (var cts in _running.Values) cts.Cancel();
        _conversionSlots.Dispose();
        _installLock.Dispose();
    }

    private sealed record AnalysisSnapshot(
        AnalysisOutcome Outcome, string DetectedType, List<SongUnit> Units, List<string> Dangerous, List<string> Warnings, string? Message)
    {
        public static AnalysisSnapshot From(AnalysisResult r) =>
            new(r.Outcome, r.DetectedType, r.Units.ToList(), r.DangerousFiles.ToList(), r.Warnings.ToList(), r.Message);

        public AnalysisResult ToResult()
        {
            var r = new AnalysisResult { Outcome = Outcome, DetectedType = DetectedType, Message = Message };
            r.Units.AddRange(Units);
            r.DangerousFiles.AddRange(Dangerous);
            r.Warnings.AddRange(Warnings);
            return r;
        }
    }
}

using Roadie.Core.Formats;
using Roadie.Core.Library;

namespace Roadie.Core.Pipeline;

public enum AnalysisOutcome { Songs, Quarantine, Unsupported, NoSongs }

public sealed class AnalysisResult
{
    public AnalysisOutcome Outcome { get; set; }
    public string DetectedType { get; set; } = "";
    public List<SongUnit> Units { get; } = [];
    public List<string> DangerousFiles { get; } = [];
    public List<string> Warnings { get; } = [];
    public string? Message { get; set; }
}

/// <summary>
/// Descobre o que um download ou importação contém (seção 9): pacote CON/LIVE, .sng, pastas de PC,
/// ex-CON ou compactados (até 2 níveis de compactado dentro de compactado).
/// </summary>
public static class Analyzer
{
    public const int MaxNesting = 2;

    /// <param name="input">Arquivo baixado/importado ou pasta importada.</param>
    /// <param name="extractDir">Pasta do staging onde compactados são extraídos.</param>
    public static AnalysisResult Analyze(string input, string extractDir, ExtractionLimits? limits = null,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var result = new AnalysisResult();

        if (Directory.Exists(input))
        {
            result.DetectedType = "Pasta";
            CollectFromDirectory(input, extractDir, 0, result, limits, ct);
            return Finish(result);
        }

        var kind = FileSignature.Detect(input);
        result.DetectedType = Describe(kind);
        switch (kind)
        {
            case FileKind.Executable or FileKind.Script:
                result.Outcome = AnalysisOutcome.Quarantine;
                result.DangerousFiles.Add(Path.GetFileName(input));
                result.Message = "O arquivo é um executável ou script. Ele foi para a quarentena e nunca será executado.";
                return result;

            case FileKind.StfsCon or FileKind.StfsLive:
                result.Units.Add(new SongUnit(input, SongKind.Con));
                break;

            case FileKind.Sng:
                result.Units.Add(new SongUnit(input, SongKind.Sng));
                break;

            case FileKind.Zip or FileKind.Rar or FileKind.SevenZip:
                ExtractAndCollect(input, extractDir, 1, result, limits, progress, ct);
                break;

            case FileKind.StfsPirs:
                result.Outcome = AnalysisOutcome.Unsupported;
                result.Message = "Pacote PIRS não é suportado. Procure a versão CON (Xbox 360) ou de PC da música.";
                return result;

            case FileKind.YargSong:
                result.Outcome = AnalysisOutcome.Unsupported;
                result.Message = "Arquivos .yargsong são exclusivos da setlist oficial do YARG.";
                return result;

            default:
                result.Outcome = AnalysisOutcome.Unsupported;
                result.Message = "Formato não reconhecido. O Roadie aceita CON/LIVE (Xbox 360), .sng, pastas de PC e .zip/.rar/.7z.";
                return result;
        }

        return Finish(result);
    }

    private static AnalysisResult Finish(AnalysisResult result)
    {
        if (result.Units.Count > 0)
        {
            result.Outcome = AnalysisOutcome.Songs;
        }
        else if (result.DangerousFiles.Count > 0)
        {
            result.Outcome = AnalysisOutcome.Quarantine;
            result.Message = "O arquivo só tinha executáveis ou scripts. Nada foi instalado.";
        }
        else
        {
            result.Outcome = AnalysisOutcome.NoSongs;
            result.Message = "Nenhuma música reconhecida (faltam chart, áudio ou songs.dta).";
        }
        return result;
    }

    private static void ExtractAndCollect(string archive, string extractDir, int depth, AnalysisResult result,
        ExtractionLimits? limits, IProgress<double>? progress, CancellationToken ct)
    {
        var target = SafeNames.UniquePath(Path.Combine(extractDir, SafeNames.Sanitize(Path.GetFileNameWithoutExtension(archive))));
        var extraction = ArchiveExtractor.Extract(archive, target, limits, depth == 1 ? progress : null, ct);
        result.DangerousFiles.AddRange(extraction.SkippedDangerous);
        result.Warnings.AddRange(extraction.Warnings);
        CollectFromDirectory(target, extractDir, depth, result, limits, ct);
    }

    private static void CollectFromDirectory(string directory, string extractDir, int depth, AnalysisResult result,
        ExtractionLimits? limits, CancellationToken ct)
    {
        result.Units.AddRange(SongUnitFinder.Find(directory, ct));

        // Compactados dentro do compactado: cada um é extraído e analisado, até o limite de aninhamento.
        var claimed = result.Units.Select(u => u.Path).ToList();
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (claimed.Any(u => file.StartsWith(u, StringComparison.OrdinalIgnoreCase))) continue;
            var kind = FileSignature.Detect(file);
            if (!FileSignature.IsArchive(kind)) continue;

            if (depth >= MaxNesting)
            {
                result.Warnings.Add($"Compactado aninhado demais ignorado: {Path.GetFileName(file)}");
                continue;
            }
            try
            {
                ExtractAndCollect(file, extractDir, depth + 1, result, limits, null, ct);
            }
            catch (PipelineException ex)
            {
                result.Warnings.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }
    }

    public static string Describe(FileKind kind) => kind switch
    {
        FileKind.StfsCon => "CON (Xbox 360)",
        FileKind.StfsLive => "LIVE (Xbox 360)",
        FileKind.StfsPirs => "PIRS",
        FileKind.Sng => "SNG",
        FileKind.YargSong => "YARGSONG",
        FileKind.Zip => "ZIP",
        FileKind.Rar => "RAR",
        FileKind.SevenZip => "7z",
        FileKind.Executable => "Executável",
        FileKind.Script => "Script",
        FileKind.Ogg => "OGG",
        FileKind.Mogg => "MOGG",
        FileKind.Midi => "MIDI",
        FileKind.Image => "Imagem",
        _ => "Desconhecido",
    };
}

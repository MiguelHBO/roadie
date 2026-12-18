using Roadie.Core.Settings;

namespace Roadie.Core.Pipeline;

public enum JobState
{
    Downloading,
    Analyzing,
    Extracting,
    AwaitingDecision,
    Converting,
    Validating,
    Installing,
    Installed,
    Skipped,
    Failed,
    Quarantined,
    Unsupported,
    Cancelled,
}

public enum JobSource { Store, Import, WatchedFolder, Peer }

public enum DecisionKind { ChooseMode, Duplicate, ProbableDuplicate, Quarantine }

public sealed record DecisionOption(string Id, string Label);

public sealed class PendingDecision
{
    public DecisionKind Kind { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public List<DecisionOption> Options { get; set; } = new();
}

public sealed class JobResultItem
{
    public string Key { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Path { get; set; }
    /// <summary>installed, replaced, skipped, failed.</summary>
    public string Action { get; set; } = "installed";
    public string? ErrorCode { get; set; }
    public string? Message { get; set; }
    public long? SongId { get; set; }
}

/// <summary>Tudo o que acontece com um download/importação até a música estar na biblioteca.</summary>
public sealed class InstallJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public JobSource Source { get; set; }
    public string OriginalName { get; set; } = string.Empty;
    public string? SourceUrl { get; set; }
    public string? PageUrl { get; set; }
    public string? PeerName { get; set; }
    public string? PeerContentId { get; set; }

    /// <summary>Arquivo ou pasta baixado/importado dentro do staging.</summary>
    public string DownloadPath { get; set; } = string.Empty;
    public string StagingPath { get; set; } = string.Empty;

    public JobState State { get; set; }
    public string Stage { get; set; } = string.Empty;
    public double Progress { get; set; }
    public long BytesReceived { get; set; }
    public long? TotalBytes { get; set; }

    public string? DetectedType { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<string> DangerousFiles { get; set; } = new();

    public PendingDecision? Decision { get; set; }
    public Dictionary<string, string> Decisions { get; set; } = new();
    public InstallMode? ForcedMode { get; set; }
    public bool CanInstallAsCon { get; set; }

    public List<JobResultItem> Results { get; set; } = new();
    public string? Engine { get; set; }
    public string? EngineVersion { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }

    public bool IsTerminal => State is JobState.Installed or JobState.Skipped or JobState.Failed
        or JobState.Quarantined or JobState.Unsupported or JobState.Cancelled;

    public int InstalledCount => Results.Count(r => r.Action is "installed" or "replaced");

    public string StateLabel => State switch
    {
        JobState.Downloading => "Baixando",
        JobState.Analyzing => "Analisando",
        JobState.Extracting => "Extraindo",
        JobState.AwaitingDecision => "Aguardando sua decisão",
        JobState.Converting => "Convertendo",
        JobState.Validating => "Validando",
        JobState.Installing => "Instalando",
        JobState.Installed => InstalledCount > 1 ? $"Instalado ({InstalledCount})" : "Instalado",
        JobState.Skipped => "Ignorado (já existia)",
        JobState.Failed => "Erro",
        JobState.Quarantined => "Quarentena",
        JobState.Unsupported => "Não suportado",
        JobState.Cancelled => "Cancelado",
        _ => State.ToString(),
    };

    public string SourceLabel => Source switch
    {
        JobSource.Store => "RhythmVerse",
        JobSource.Import => "Importação",
        JobSource.WatchedFolder => "Pasta monitorada",
        JobSource.Peer => PeerName is null ? "Amigo" : $"Amigo: {PeerName}",
        _ => Source.ToString(),
    };
}

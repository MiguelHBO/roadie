namespace Roadie.Core.Library;

public enum SongKind { Folder, Sng, Con, ExCon }

public enum SongOrigin { RhythmVerse, Peer, Import, Existing }

public sealed record PackSong(string? Title, string? Artist, string? Charter);

public sealed record SongFileEntry(string RelativePath, long Size, long ModifiedTicks, string Hash);

/// <summary>Uma unidade de música da biblioteca: pasta, .sng ou pacote CON (que pode ter várias músicas).</summary>
public sealed class SongRecord
{
    public long Id { get; set; }
    public required string ContentId { get; set; }
    public required string Path { get; set; }
    public string? Root { get; set; }
    public SongKind Kind { get; set; }
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? Charter { get; set; }
    public string? Genre { get; set; }
    public int? Year { get; set; }
    public long? LengthMs { get; set; }
    public int SongCount { get; set; } = 1;
    public List<PackSong> PackSongs { get; set; } = new();
    public string? Instruments { get; set; }
    public string? LogicalKey { get; set; }
    public string? CoverPath { get; set; }
    public SongOrigin Origin { get; set; }
    public string? OriginUrl { get; set; }
    public string? OriginPeer { get; set; }
    public string? JobId { get; set; }
    public string YargStatus { get; set; } = "unknown";
    public long TotalBytes { get; set; }
    public DateTime? InstalledAt { get; set; }
    public DateTime LastScannedAt { get; set; }
    public bool IsValid { get; set; } = true;
    public string? Problem { get; set; }

    public string DisplayTitle => SongCount > 1
        ? $"Pack ({SongCount} músicas)"
        : Title ?? System.IO.Path.GetFileName(Path);

    public string FormatLabel => Kind switch
    {
        SongKind.Folder => "Pasta",
        SongKind.Sng => "SNG",
        SongKind.Con => "CON",
        SongKind.ExCon => "ex-CON",
        _ => Kind.ToString(),
    };

    public string OriginLabel => Origin switch
    {
        SongOrigin.RhythmVerse => "RhythmVerse",
        SongOrigin.Peer => OriginPeer is null ? "Amigo" : $"Amigo: {OriginPeer}",
        SongOrigin.Import => "Importada",
        _ => "Já existente",
    };
}

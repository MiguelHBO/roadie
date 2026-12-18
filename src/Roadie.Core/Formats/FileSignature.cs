namespace Roadie.Core.Formats;

public enum FileKind
{
    Unknown,
    StfsCon,
    StfsLive,
    StfsPirs,
    Sng,
    YargSong,
    Zip,
    Rar,
    SevenZip,
    Executable,
    Script,
    Ogg,
    Mogg,
    Midi,
    Image,
}

/// <summary>
/// Detecta o tipo de arquivo pelo conteúdo (primeiros bytes), não pela extensão.
/// Arquivos do RhythmVerse muitas vezes não têm extensão (ex.: FlowerInAHurricane_rb3con).
/// </summary>
public static class FileSignature
{
    private static readonly HashSet<string> ExecutableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".msi", ".msp", ".sys", ".cpl", ".pif", ".ocx",
    };

    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".lnk", ".reg", ".url", ".jar", ".appx", ".msix", ".appinstaller", ".scf", ".inf",
    };

    public static FileKind Detect(string path)
    {
        Span<byte> head = stackalloc byte[8];
        int read;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            read = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }

        var byExtension = DetectByExtension(path);
        // Extensões perigosas sempre vencem: um .exe é tratado como executável mesmo sem cabeçalho MZ.
        if (byExtension is FileKind.Executable or FileKind.Script)
        {
            return byExtension;
        }

        var kind = Detect(head[..read]);
        return kind != FileKind.Unknown ? kind : byExtension;
    }

    public static FileKind Detect(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith("CON "u8)) return FileKind.StfsCon;
        if (h.StartsWith("LIVE"u8)) return FileKind.StfsLive;
        if (h.StartsWith("PIRS"u8)) return FileKind.StfsPirs;
        if (h.StartsWith("SNGPKG"u8)) return FileKind.Sng;
        if (h.StartsWith("PK\x03\x04"u8) || h.StartsWith("PK\x05\x06"u8)) return FileKind.Zip;
        if (h.StartsWith("Rar!\x1A\x07"u8)) return FileKind.Rar;
        if (h.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C })) return FileKind.SevenZip;
        if (h.StartsWith("MZ"u8)) return FileKind.Executable;
        if (h.StartsWith("OggS"u8)) return FileKind.Ogg;
        if (h.StartsWith("MThd"u8)) return FileKind.Midi;
        if (h.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) || h.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }))
            return FileKind.Image;
        return FileKind.Unknown;
    }

    public static FileKind DetectByExtension(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return FileKind.Unknown;
        if (ExecutableExtensions.Contains(ext)) return FileKind.Executable;
        if (ScriptExtensions.Contains(ext)) return FileKind.Script;
        return ext.ToLowerInvariant() switch
        {
            ".sng" => FileKind.Sng,
            ".yargsong" => FileKind.YargSong,
            ".zip" => FileKind.Zip,
            ".rar" => FileKind.Rar,
            ".7z" => FileKind.SevenZip,
            ".mogg" => FileKind.Mogg,
            ".ogg" or ".opus" => FileKind.Ogg,
            ".mid" or ".midi" => FileKind.Midi,
            ".png" or ".jpg" or ".jpeg" => FileKind.Image,
            _ => FileKind.Unknown,
        };
    }

    /// <summary>Executáveis e scripts nunca são executados nem instalados.</summary>
    public static bool IsDangerousName(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && (ExecutableExtensions.Contains(ext) || ScriptExtensions.Contains(ext));
    }

    public static bool IsDangerous(string path) =>
        IsDangerousName(path) || Detect(path) is FileKind.Executable or FileKind.Script;

    public static bool IsStfs(FileKind kind) => kind is FileKind.StfsCon or FileKind.StfsLive;

    public static bool IsArchive(FileKind kind) => kind is FileKind.Zip or FileKind.Rar or FileKind.SevenZip;
}

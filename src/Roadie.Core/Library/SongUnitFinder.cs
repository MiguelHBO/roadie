using Roadie.Core.Formats;

namespace Roadie.Core.Library;

public sealed record SongUnit(string Path, SongKind Kind);

/// <summary>
/// Encontra unidades de música em uma pasta: pastas no formato de PC, .sng, pacotes CON/LIVE e ex-CONs.
/// Não segue links simbólicos/junções.
/// </summary>
public static class SongUnitFinder
{
    public static readonly string[] ChartFiles = ["notes.mid", "notes.midi", "notes.chart"];

    /// <summary>Mesma lista do YARG.Core (SongEntry.IniBase.SupportedFormats): .flac, por exemplo, não toca.</summary>
    public static readonly string[] AudioExtensions = [".opus", ".ogg", ".mp3", ".wav", ".aiff"];

    private static readonly HashSet<string> NonPackageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".opus", ".mp3", ".wav", ".aiff", ".aif", ".flac", ".png", ".jpg", ".jpeg", ".bmp", ".gif",
        ".webm", ".mp4", ".avi", ".mkv", ".mid", ".midi", ".chart", ".ini", ".txt", ".dta", ".json", ".xml",
        ".lrc", ".pdf", ".zip", ".rar", ".7z", ".mogg", ".yargsong", ".sng", ".md", ".html", ".url", ".db",
    };

    private const int MaxDepth = 16;

    public static List<SongUnit> Find(string path, CancellationToken ct = default)
    {
        var units = new List<SongUnit>();
        if (File.Exists(path))
        {
            var kind = ClassifyFile(path);
            if (kind is not null) units.Add(new SongUnit(Path.GetFullPath(path), kind.Value));
            return units;
        }
        if (Directory.Exists(path)) Walk(new DirectoryInfo(path), 0, units, ct);
        return units;
    }

    public static bool IsSongFolder(string directory) =>
        ChartFiles.Any(c => File.Exists(Path.Combine(directory, c))) ||
        File.Exists(Path.Combine(directory, "song.ini"));

    public static bool IsExConSongsFolder(string directory) =>
        string.Equals(Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar)), "songs", StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(directory, "songs.dta"));

    /// <summary>Classifica um arquivo solto: .sng ou CON/LIVE (pela assinatura). Outros → null.</summary>
    public static SongKind? ClassifyFile(string file)
    {
        var ext = Path.GetExtension(file);
        if (ext.Equals(".sng", StringComparison.OrdinalIgnoreCase)) return SongKind.Sng;
        if (ext.Length > 0 && NonPackageExtensions.Contains(ext)) return null;
        try
        {
            var info = new FileInfo(file);
            if (info.Length < 0xC000) return null; // menor que o cabeçalho STFS
            var kind = FileSignature.Detect(file);
            if (FileSignature.IsStfs(kind)) return SongKind.Con;
            if (kind == FileKind.Sng) return SongKind.Sng;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    private static void Walk(DirectoryInfo dir, int depth, List<SongUnit> units, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > MaxDepth) return;
        if (dir.Name.EndsWith(SafeNames.LibraryTempSuffix, StringComparison.OrdinalIgnoreCase)) return;

        if (IsExConSongsFolder(dir.FullName))
        {
            units.Add(new SongUnit(dir.FullName, SongKind.ExCon));
            return;
        }
        if (IsSongFolder(dir.FullName))
        {
            units.Add(new SongUnit(dir.FullName, SongKind.Folder));
            return;
        }

        IEnumerable<FileInfo> files;
        IEnumerable<DirectoryInfo> subdirs;
        try
        {
            files = dir.EnumerateFiles();
            subdirs = dir.EnumerateDirectories();
        }
        catch (UnauthorizedAccessException) { return; }
        catch (IOException) { return; }

        foreach (var file in files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            var kind = ClassifyFile(file.FullName);
            if (kind is not null) units.Add(new SongUnit(file.FullName, kind.Value));
        }

        foreach (var sub in subdirs.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            if ((sub.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
            Walk(sub, depth + 1, units, ct);
        }
    }
}

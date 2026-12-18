using System.Diagnostics;

namespace Roadie.Core.Game;

/// <summary>
/// Onde o YARG guarda seus dados (confirmado no código do YARG, spike S3):
/// %USERPROFILE%\AppData\LocalLow\YARC\YARG\{release|nightly|dev}, com settings.json, songcache.bin e badsongs.txt.
/// </summary>
public sealed class YargPaths
{
    public static readonly string[] Channels = ["release", "nightly", "dev"];

    public YargPaths(string dataFolder) => DataFolder = dataFolder;

    public string DataFolder { get; }
    public string SettingsFile => Path.Combine(DataFolder, "settings.json");
    public string SongCache => Path.Combine(DataFolder, "songcache.bin");
    public string BadSongs => Path.Combine(DataFolder, "badsongs.txt");

    public bool Exists => Directory.Exists(DataFolder);

    public static string LocalLow =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");

    public static YargPaths ForChannel(string channel, string? localLow = null) =>
        new(Path.Combine(localLow ?? LocalLow, "YARC", "YARG", channel));

    /// <summary>Canais com pasta de dados existente, o configurado primeiro.</summary>
    public static List<YargPaths> Detect(string preferredChannel = "release", string? localLow = null)
    {
        var order = Channels.OrderBy(c => c == preferredChannel ? 0 : 1).ToList();
        return order.Select(c => ForChannel(c, localLow)).Where(p => p.Exists).ToList();
    }
}

/// <summary>Procura o executável do YARG instalado pelo YARC Launcher ou em pastas comuns.</summary>
public static class YargLocator
{
    public const string ExecutableName = "YARG.exe";

    public static List<string> FindExecutables()
    {
        var found = new List<string>();
        var roots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YARC"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "YARC"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "YARG"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "YARG"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "YARG"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "YARG"),
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 5, IgnoreInaccessible = true };
                found.AddRange(Directory.EnumerateFiles(root, ExecutableName, options));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        // Instalações mais recentes primeiro.
        return found.Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    public static bool IsValidExecutable(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
        Path.GetFileName(path).Equals(ExecutableName, StringComparison.OrdinalIgnoreCase);

    /// <summary>O YARG está aberto? (alterar settings.json com o jogo aberto seria sobrescrito por ele.)</summary>
    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExecutableName));
        try { return processes.Length > 0; }
        finally { foreach (var p in processes) p.Dispose(); }
    }
}

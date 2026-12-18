namespace Roadie.Core;

/// <summary>
/// Pastas de dados do aplicativo (%LOCALAPPDATA%\Roadie). Nada aqui fica dentro das pastas lidas pelo YARG.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roadie");
        Originals = Path.Combine(Root, "originais");
    }

    public string Root { get; }
    public string Database => Path.Combine(Root, "roadie.db");
    public string Staging => Path.Combine(Root, "staging");
    public string Quarantine => Path.Combine(Root, "quarentena");
    public string CoverCache => Path.Combine(Root, "cache", "capas");
    public string WebView2 => Path.Combine(Root, "WebView2");
    public string Logs => Path.Combine(Root, "logs");

    /// <summary>Pasta de originais; pode ser movida para outro disco nas configurações.</summary>
    public string Originals { get; set; }

    public string JobStaging(string jobId) => Path.Combine(Staging, jobId);

    public void EnsureCreated()
    {
        foreach (var dir in new[] { Root, Staging, Originals, Quarantine, CoverCache, WebView2, Logs })
        {
            Directory.CreateDirectory(dir);
        }
    }
}

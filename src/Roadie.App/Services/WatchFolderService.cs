using Roadie.Core.Settings;

namespace Roadie.App.Services;

/// <summary>
/// Pasta monitorada (seção 7.4): desligada por padrão; quando ligada, só <b>sugere</b> a importação
/// de arquivos novos que parecem músicas. Nada é importado sem o usuário confirmar.
/// </summary>
public sealed class WatchFolderService : IDisposable
{
    private static readonly string[] Extensions = [".sng", ".zip", ".rar", ".7z"];
    private static readonly string[] PartialExtensions = [".crdownload", ".part", ".tmp", ".partial", ".download"];

    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;

    /// <summary>Um arquivo novo terminou de ser gravado e parece uma música (chamado na thread da interface).</summary>
    public event Action<string>? Suggested;

    public string? Folder { get; private set; }

    public void Apply(AppSettings settings)
    {
        var folder = settings.WatchFolderEnabled ? settings.WatchFolder : null;
        if (string.Equals(folder, Folder, StringComparison.OrdinalIgnoreCase) && (_watcher is not null) == (folder is not null)) return;
        Stop();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        Folder = folder;
        _cts = new CancellationTokenSource();
        _watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size };
        _watcher.Created += (_, e) => Consider(e.FullPath);
        _watcher.Renamed += (_, e) => Consider(e.FullPath);
        _watcher.EnableRaisingEvents = true;
        Serilog.Log.Information("Pasta monitorada: {Folder}", folder);
    }

    public static bool LooksLikeSong(string path)
    {
        var name = Path.GetFileName(path);
        if (PartialExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase))) return false;
        if (name.EndsWith("_rb3con", StringComparison.OrdinalIgnoreCase)) return true;
        return Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    private void Consider(string path)
    {
        if (!LooksLikeSong(path)) return;
        lock (_seen) if (!_seen.Add(path)) return;
        var ct = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            if (await WaitUntilCompleteAsync(path, ct)) Ui.Post(() => Suggested?.Invoke(path));
        }, ct);
    }

    /// <summary>Espera o arquivo parar de crescer e poder ser aberto com exclusividade (download terminado).</summary>
    private static async Task<bool> WaitUntilCompleteAsync(string path, CancellationToken ct)
    {
        long last = -1;
        var limit = DateTime.UtcNow.AddHours(2);
        while (!ct.IsCancellationRequested && DateTime.UtcNow < limit)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                if (!File.Exists(path)) return false;
                var size = new FileInfo(path).Length;
                if (size > 0 && size == last)
                {
                    using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    return true;
                }
                last = size;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (OperationCanceledException) { return false; }
        }
        return false;
    }

    private void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _watcher?.Dispose();
        _watcher = null;
        Folder = null;
    }

    public void Dispose() => Stop();
}

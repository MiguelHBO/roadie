using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Roadie.App.Services;

/// <summary>Executa na thread da interface (os serviços do Core avisam de outras threads).</summary>
public static class Ui
{
    public static void Post(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    /// <summary>Agrupa chamadas seguidas (ex.: dezenas de mudanças na biblioteca) em uma só.</summary>
    public static Action Debounce(TimeSpan delay, Action action)
    {
        DispatcherTimer? timer = null;
        return () => Post(() =>
        {
            timer ??= new DispatcherTimer(delay, DispatcherPriority.Background, (_, _) => { timer!.Stop(); action(); },
                Application.Current.Dispatcher);
            timer.Stop();
            timer.Start();
        });
    }

    public static bool Confirm(string message, string title = "Roadie") =>
        MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}

/// <summary>Abre pastas e links fora do launcher.</summary>
public static class Shell
{
    public static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Serilog.Log.Warning(ex, "Falha ao abrir {Path}", path);
        }
    }

    /// <summary>Só http/https: um link vindo de outro peer nunca abre um protocolo arbitrário.</summary>
    public static void OpenUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Serilog.Log.Warning(ex, "Falha ao abrir {Url}", url);
        }
    }
}

/// <summary>Quem sabe cancelar cada download em andamento (navegador da Loja ou transferência de amigo).</summary>
public sealed class DownloadRegistry
{
    private readonly ConcurrentDictionary<string, Action> _cancel = new();

    public void Register(string jobId, Action cancel) => _cancel[jobId] = cancel;

    public void Unregister(string jobId) => _cancel.TryRemove(jobId, out _);

    public bool TryCancel(string jobId)
    {
        if (!_cancel.TryRemove(jobId, out var cancel)) return false;
        try { cancel(); } catch (Exception ex) { Serilog.Log.Warning(ex, "Falha ao cancelar o download {Id}", jobId); }
        return true;
    }
}

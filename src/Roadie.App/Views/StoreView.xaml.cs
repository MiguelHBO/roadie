using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Roadie.App.Services;
using Roadie.App.ViewModels;
using Roadie.Core.Pipeline;

namespace Roadie.App.Views;

public sealed partial class StoreTab : ObservableObject
{
    public StoreTab(WebView2 web) => Web = web;

    public WebView2 Web { get; }

    /// <summary>Última página do RhythmVerse visitada nesta aba (ou na que a abriu): vai para o job como origem.</summary>
    public string? LastRhythmVersePage { get; set; }

    [ObservableProperty] private string _title = "Nova aba";
    [ObservableProperty] private bool _canClose;
}

/// <summary>
/// Loja (seção 7): o RhythmVerse num navegador real (WebView2). O Roadie não lê as páginas;
/// só intercepta os downloads e os entrega ao pipeline de instalação.
/// </summary>
public partial class StoreView : UserControl
{
    private const string RuntimeUrl = "https://developer.microsoft.com/microsoft-edge/webview2/";
    private readonly ObservableCollection<StoreTab> _tabs = [];
    private CoreWebView2Environment? _env;
    private StoreTab? _current;
    private StoreViewModel? _vm;
    private bool _initStarted;
    private string? _pendingUrl;

    public StoreView()
    {
        InitializeComponent();
        TabStrip.ItemsSource = _tabs;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is StoreViewModel old)
            {
                old.NavigateRequested -= Navigate;
                old.Activated -= ScheduleStart;
            }
            _vm = e.NewValue as StoreViewModel;
            if (_vm is not null)
            {
                _vm.NavigateRequested += Navigate;
                _vm.Activated += ScheduleStart;
            }
        };
        // Na primeira montagem da janela a Loja fica "visível" por um instante, antes de os bindings existirem:
        // só inicia o navegador quando a tela continua visível depois que os bindings e o layout assentam.
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) ScheduleStart();
        };
    }

    private CoreWebView2? Core => _current?.Web.CoreWebView2;

    /// <summary>
    /// Agenda o início do navegador. Prioridade Background: roda depois dos bindings (DataBind) e do layout,
    /// sem depender de a fila ficar ociosa (ContextIdle às vezes não chegava a rodar e a Loja ficava em "Abrindo…").
    /// </summary>
    private void ScheduleStart()
    {
        if (!_initStarted) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(StartIfVisible));
    }

    private async void StartIfVisible()
    {
        if (_initStarted) return;
        if (!IsVisible || _vm is null)
        {
            Serilog.Log.Debug("Loja: início adiado (visível={Visible}, vm={HasVm})", IsVisible, _vm is not null);
            return;
        }
        _initStarted = true;
        await InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        if (_vm is null) return;
        PlaceholderText.Text = "Abrindo a Loja…";
        PlaceholderActions.Visibility = Visibility.Collapsed;
        Placeholder.Visibility = Visibility.Visible;
        try
        {
            // Perfil próprio e persistente: o login no RhythmVerse continua salvo entre aberturas.
            Serilog.Log.Information("Loja: criando o ambiente WebView2 em {Folder}", _vm.Services.Paths.WebView2);
            _env ??= await CoreWebView2Environment.CreateAsync(null, _vm.Services.Paths.WebView2);
            Serilog.Log.Information("Loja: WebView2 {Version}", _env.BrowserVersionString);
            var url = _pendingUrl ?? _vm.TakePendingUrl() ?? _vm.HomeUrl;
            _pendingUrl = null;
            await AddTabAsync(url, opener: null);
            Serilog.Log.Information("Loja: navegador pronto");
            Placeholder.Visibility = Visibility.Collapsed;
            _vm.ClearBrowsingDataHandler = async () =>
            {
                if (_tabs.FirstOrDefault()?.Web.CoreWebView2 is { } core) await core.Profile.ClearBrowsingDataAsync();
            };
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowInitError("A Loja precisa do Microsoft Edge WebView2 Runtime, que não está instalado neste computador.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao abrir o navegador da Loja");
            ShowInitError("Não foi possível abrir o navegador da Loja: " + ex.Message);
        }
    }

    private void ShowInitError(string message)
    {
        PlaceholderText.Text = message;
        PlaceholderActions.Visibility = Visibility.Visible;
        Placeholder.Visibility = Visibility.Visible;
        _initStarted = false;
    }

    private async Task<StoreTab> AddTabAsync(string? url, StoreTab? opener)
    {
        var web = new WebView2
        {
            AllowExternalDrop = false,
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 32, 32, 32),
        };
        WebHost.Children.Add(web);
        var tab = new StoreTab(web) { LastRhythmVersePage = opener?.LastRhythmVersePage };
        _tabs.Add(tab);
        UpdateTabs();
        // A aba precisa estar visível para o WebView2 criar a janela dele.
        Select(tab);

        await web.EnsureCoreWebView2Async(_env);
        var core = web.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.DownloadStarting += (_, e) => OnDownloadStarting(tab, e);
        core.NewWindowRequested += (_, e) => OnNewWindowRequested(tab, e);
        core.NavigationStarting += OnNavigationStarting;
        core.LaunchingExternalUriScheme += OnLaunchingExternalUriScheme;
        core.WindowCloseRequested += (_, _) => CloseTab(tab);
        core.DocumentTitleChanged += (_, _) => tab.Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? "Nova aba" : core.DocumentTitle;
        core.SourceChanged += (_, _) =>
        {
            RememberPage(tab);
            if (tab == _current) UpdateAddress();
        };
        core.HistoryChanged += (_, _) =>
        {
            if (tab == _current) UpdateNavButtons();
        };
        core.NavigationCompleted += (_, _) =>
        {
            RememberPage(tab);
            if (tab == _current)
            {
                UpdateAddress();
                UpdateNavButtons();
            }
        };

        if (url is not null) core.Navigate(url);
        return tab;
    }

    private static bool IsRhythmVerse(Uri uri) =>
        uri.Host.Equals("rhythmverse.co", StringComparison.OrdinalIgnoreCase)
        || uri.Host.EndsWith(".rhythmverse.co", StringComparison.OrdinalIgnoreCase);

    private static void RememberPage(StoreTab tab)
    {
        if (Uri.TryCreate(tab.Web.CoreWebView2?.Source, UriKind.Absolute, out var uri) && IsRhythmVerse(uri))
            tab.LastRhythmVersePage = uri.AbsoluteUri;
    }

    // ------------------------------------------------------------ abas

    private void Select(StoreTab tab)
    {
        _current = tab;
        foreach (var t in _tabs) t.Web.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;
        if (!ReferenceEquals(TabStrip.SelectedItem, tab)) TabStrip.SelectedItem = tab;
        UpdateAddress();
        UpdateNavButtons();
    }

    private void UpdateTabs()
    {
        TabStrip.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var t in _tabs) t.CanClose = _tabs.Count > 1;
    }

    private void CloseTab(StoreTab tab)
    {
        if (_tabs.Count <= 1) return;
        var index = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        WebHost.Children.Remove(tab.Web);
        tab.Web.Dispose();
        UpdateTabs();
        if (tab == _current) Select(_tabs[Math.Clamp(index, 0, _tabs.Count - 1)]);
    }

    private void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TabStrip.SelectedItem is StoreTab tab && tab != _current) Select(tab);
    }

    private void OnCloseTab(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: StoreTab tab }) CloseTab(tab);
    }

    /// <summary>Pop-ups (ex.: página do host de download) abrem numa aba interna, onde o download também é interceptado.</summary>
    private async void OnNewWindowRequested(StoreTab opener, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Uri) && !IsWebUri(e.Uri, allowAbout: true))
        {
            e.Handled = true;
            return;
        }
        var deferral = e.GetDeferral();
        try
        {
            var tab = await AddTabAsync(null, opener);
            e.NewWindow = tab.Web.CoreWebView2;
            e.Handled = true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falha ao abrir nova aba da Loja");
        }
        finally
        {
            deferral.Complete();
        }
    }

    // ------------------------------------------------------------ segurança da navegação

    private static bool IsWebUri(string? text, bool allowAbout = false) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || (allowAbout && uri.Scheme == "about"));

    /// <summary>Só http(s) dentro da Loja: file:// e protocolos de aplicativos externos são bloqueados (seção 7.2).</summary>
    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsWebUri(e.Uri, allowAbout: true)) return;
        e.Cancel = true;
        var scheme = Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ? uri.Scheme : "?";
        _vm?.Notices.Show($"A Loja bloqueou um link do tipo \"{scheme}:\" (só páginas da web abrem aqui).", NoticeKind.Info);
    }

    private void OnLaunchingExternalUriScheme(object? sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e)
    {
        e.Cancel = true;
        var scheme = Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ? uri.Scheme : "?";
        _vm?.Notices.Show($"A Loja não abre outros aplicativos (link \"{scheme}:\" bloqueado).", NoticeKind.Info);
    }

    // ------------------------------------------------------------ downloads (seção 7.3)

    private void OnDownloadStarting(StoreTab tab, CoreWebView2DownloadStartingEventArgs e)
    {
        if (_vm is null) return;
        var operation = e.DownloadOperation;
        var name = Path.GetFileName(e.ResultFilePath);
        if (string.IsNullOrWhiteSpace(name)) name = "download";
        var pipeline = _vm.Services.Pipeline;

        InstallJob job;
        try
        {
            job = pipeline.BeginDownload(JobSource.Store, name, operation.Uri, tab.LastRhythmVersePage, totalBytes: Total(operation));
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha ao preparar o download {Name}", name);
            e.Cancel = true;
            _vm.Notices.Show($"Não foi possível iniciar o download de {name}: {ex.Message}", NoticeKind.Error);
            return;
        }

        // O arquivo vai direto para o staging do job; a barra de downloads do navegador fica oculta.
        e.ResultFilePath = job.DownloadPath;
        e.Handled = true;

        var jobId = job.Id;
        var downloads = _vm.Downloads;
        downloads.Register(jobId, operation.Cancel);
        var throttle = Stopwatch.StartNew();
        operation.BytesReceivedChanged += (_, _) =>
        {
            if (throttle.ElapsedMilliseconds < 200) return;
            throttle.Restart();
            pipeline.ReportDownloadProgress(jobId, operation.BytesReceived, Total(operation));
        };
        operation.StateChanged += (_, _) =>
        {
            switch (operation.State)
            {
                case CoreWebView2DownloadState.Completed:
                    downloads.Unregister(jobId);
                    pipeline.ReportDownloadProgress(jobId, operation.BytesReceived, Total(operation));
                    pipeline.CompleteDownload(jobId);
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    downloads.Unregister(jobId);
                    var reason = operation.InterruptReason;
                    pipeline.FailDownload(jobId, Describe(reason), cancelled: reason == CoreWebView2DownloadInterruptReason.UserCanceled);
                    break;
            }
        };
    }

    private static long? Total(CoreWebView2DownloadOperation operation) =>
        operation.TotalBytesToReceive is ulong total && total > 0 ? (long)total : null;

    private static string Describe(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkTimeout
            or CoreWebView2DownloadInterruptReason.NetworkDisconnected => "A conexão caiu durante o download. Tente baixar de novo.",
        CoreWebView2DownloadInterruptReason.FileNoSpace => "Sem espaço em disco para o download.",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden
            => "O servidor recusou o download (talvez seja preciso fazer login).",
        CoreWebView2DownloadInterruptReason.ServerBadContent or CoreWebView2DownloadInterruptReason.ServerNoRange
            => "O servidor não entregou o arquivo. Tente de novo mais tarde.",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy or CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed
            or CoreWebView2DownloadInterruptReason.FileMalicious => "O Windows bloqueou o arquivo baixado.",
        CoreWebView2DownloadInterruptReason.FileAccessDenied or CoreWebView2DownloadInterruptReason.FileFailed
            => "Não foi possível gravar o arquivo baixado.",
        CoreWebView2DownloadInterruptReason.UserShutdown => "O download foi interrompido porque o Roadie foi fechado.",
        _ => $"Download interrompido ({reason}).",
    };

    // ------------------------------------------------------------ barra

    private void Navigate(string url)
    {
        if (!IsWebUri(url)) return;
        if (Core is { } core) core.Navigate(url);
        else _pendingUrl = url;
    }

    private void UpdateAddress()
    {
        if (Uri.TryCreate(Core?.Source, UriKind.Absolute, out var uri) && uri.Scheme != "about")
        {
            HostText.Text = uri.Host;
            PathText.Text = uri.PathAndQuery == "/" ? "" : uri.PathAndQuery;
            LockGlyph.Text = uri.Scheme == Uri.UriSchemeHttps ? "\uE72E" : "\uE7BA";
        }
        else
        {
            HostText.Text = "";
            PathText.Text = "";
            LockGlyph.Text = "";
        }
    }

    private void UpdateNavButtons()
    {
        BackButton.IsEnabled = Core?.CanGoBack ?? false;
        ForwardButton.IsEnabled = Core?.CanGoForward ?? false;
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (Core is { CanGoBack: true } core) core.GoBack();
    }

    private void OnForward(object sender, RoutedEventArgs e)
    {
        if (Core is { CanGoForward: true } core) core.GoForward();
    }

    private void OnReload(object sender, RoutedEventArgs e) => Core?.Reload();

    private void OnHome(object sender, RoutedEventArgs e)
    {
        if (_vm is not null) Navigate(_vm.HomeUrl);
    }

    private void OnOpenExternal(object sender, RoutedEventArgs e) => Shell.OpenUrl(Core?.Source);

    private void OnGetRuntime(object sender, RoutedEventArgs e) => Shell.OpenUrl(RuntimeUrl);

    private async void OnRetryInit(object sender, RoutedEventArgs e)
    {
        if (_initStarted) return;
        _initStarted = true;
        await InitializeAsync();
    }
}

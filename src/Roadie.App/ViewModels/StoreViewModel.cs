using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Roadie.App.Services;

namespace Roadie.App.ViewModels;

/// <summary>Loja: o navegador em si vive no code-behind (WebView2); aqui ficam o estado e as pontes.</summary>
public sealed partial class StoreViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public StoreViewModel(MainViewModel main) => _main = main;

    public AppServices Services => _main.Services;
    public NotificationCenter Notices => _main.Notices;
    public DownloadRegistry Downloads => _main.Downloads;
    public InstallsViewModel Installs => _main.Installs;

    public string HomeUrl => Services.Settings.Current.StoreHomeUrl;

    [ObservableProperty]
    private bool _showDownloads = true;

    /// <summary>Endereço pedido antes de o navegador existir (ex.: "Abrir no RhythmVerse" vindo da Sala).</summary>
    public string? PendingUrl { get; private set; }

    public event Action<string>? NavigateRequested;

    /// <summary>O usuário abriu a Loja: a tela cria o navegador, se ainda não criou.</summary>
    public event Action? Activated;

    public void Activate() => Activated?.Invoke();

    /// <summary>Preenchido pela tela quando o navegador já foi criado.</summary>
    public Func<Task>? ClearBrowsingDataHandler { get; set; }

    public void Navigate(string url)
    {
        if (NavigateRequested is null) PendingUrl = url;
        else NavigateRequested(url);
    }

    public string? TakePendingUrl()
    {
        var url = PendingUrl;
        PendingUrl = null;
        return url;
    }

    [RelayCommand]
    private void OpenQueue() => _main.Section = Section.Installs;
}

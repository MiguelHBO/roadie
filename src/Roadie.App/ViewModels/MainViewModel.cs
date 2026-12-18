using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Roadie.App.Services;
using Roadie.Core.Pipeline;

namespace Roadie.App.ViewModels;

public enum Section { Home, Store, Installs, Library, Room, Settings }

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(AppServices services, NotificationCenter notices, DownloadRegistry downloads, WatchFolderService watch)
    {
        Services = services;
        Notices = notices;
        Downloads = downloads;
        Watch = watch;
        Installs = new InstallsViewModel(this);
        Library = new LibraryViewModel(this);
        Room = new RoomViewModel(this);
        Store = new StoreViewModel(this);
        Home = new HomeViewModel(this);
        Settings = new SettingsViewModel(this);

        Installs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(InstallsViewModel.ActiveCount) or nameof(InstallsViewModel.DecisionCount))
                OnPropertyChanged(nameof(InstallsBadge));
        };

        watch.Suggested += path => Notices.Show(
            $"Arquivo novo em {Path.GetFileName(Path.GetDirectoryName(path))}: {Path.GetFileName(path)}. Importar para a biblioteca?",
            NoticeKind.Info,
            ("Importar", () => Installs.Import([path], JobSource.WatchedFolder)),
            ("Ignorar", () => { }));
        watch.Apply(services.Settings.Current);
        services.Settings.Changed += s => Ui.Post(() => watch.Apply(s));
    }

    public AppServices Services { get; }
    public NotificationCenter Notices { get; }
    public DownloadRegistry Downloads { get; }
    public WatchFolderService Watch { get; }

    public HomeViewModel Home { get; }
    public StoreViewModel Store { get; }
    public InstallsViewModel Installs { get; }
    public LibraryViewModel Library { get; }
    public RoomViewModel Room { get; }
    public SettingsViewModel Settings { get; }

    public string Version => AppServices.Version;

    [ObservableProperty]
    private Section _section = Section.Home;

    /// <summary>Contador ao lado de "Instalações": jobs em andamento + decisões pendentes.</summary>
    public int InstallsBadge => Installs.ActiveCount + Installs.DecisionCount;

    /// <summary>Pedido para minimizar a janela (ao abrir o jogo).</summary>
    public event Action? MinimizeRequested;

    public void RequestMinimize() => MinimizeRequested?.Invoke();

    [RelayCommand]
    private void Navigate(Section section) => Section = section;

    partial void OnSectionChanged(Section value)
    {
        if (value == Section.Store) Store.Activate();
    }

    /// <summary>Tarefas da abertura: retomar jobs, limpar staging, revarrer a biblioteca e reconectar à sala.</summary>
    public async Task StartAsync()
    {
        try
        {
            await Task.Run(() =>
            {
                Services.Pipeline.ResumeInterrupted();
                Services.Pipeline.CleanupStaging();
                Services.Pipeline.PurgeExpiredOriginals();
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Falha nas tarefas de abertura");
        }

        await Library.RescanAsync(quiet: true);
        Home.Refresh();

        if (!Services.ConverterAvailable)
            Notices.Show("O conversor de CON não foi encontrado (pasta \"converter\"). Reinstale o Roadie para converter músicas de console.",
                NoticeKind.Warning);

        var s = Services.Settings.Current;
        if (Services.Room.HasRoom && s.SyncEnabled) await Room.ConnectAsync(quiet: true);
    }
}

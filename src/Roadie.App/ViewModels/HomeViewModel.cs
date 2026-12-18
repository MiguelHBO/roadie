using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Roadie.App.Services;
using Roadie.Core.Game;

namespace Roadie.App.ViewModels;

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public HomeViewModel(MainViewModel main)
    {
        _main = main;
        Refresh();
    }

    private AppServices Services => _main.Services;
    public LibraryViewModel Library => _main.Library;
    public InstallsViewModel Installs => _main.Installs;
    public RoomViewModel Room => _main.Room;

    [ObservableProperty] private string _gameTitle = "YARG";
    [ObservableProperty] private string _gameStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    private bool _canPlay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    private bool _isGameRunning;

    [ObservableProperty] private int _newSinceLastPlay;
    [ObservableProperty] private string? _yargWarning;
    [ObservableProperty] private bool _canFixYarg;

    public string PlayLabel => IsGameRunning ? "Jogando…" : "JOGAR";

    public void Refresh()
    {
        var s = Services.Settings.Current;
        bool found = YargLocator.IsValidExecutable(s.YargExePath);
        GameTitle = $"YARG ({s.YargChannel})";
        GameStatus = found ? s.YargExePath! : "YARG não encontrado. Indique o YARG.exe em Configurações → Jogo.";
        CanPlay = found && !IsGameRunning;
        NewSinceLastPlay = s.LastGameLaunch is { } last ? Services.Library.CountInstalledSince(last) : 0;
        UpdateYargWarning();
    }

    private void UpdateYargWarning()
    {
        var root = Services.Settings.Current.LibraryRoot;
        CanFixYarg = false;
        YargWarning = null;
        if (string.IsNullOrWhiteSpace(root)) return;
        if (Services.YargData is not { } yarg || !File.Exists(yarg.SettingsFile))
        {
            YargWarning = "As configurações do YARG ainda não existem. Abra o YARG uma vez; depois o Roadie poderá adicionar a pasta da biblioteca a ele.";
            return;
        }
        var folders = YargSettingsFile.ReadSongFolders(yarg.SettingsFile);
        if (folders is null)
        {
            YargWarning = $"Não reconheci o formato das configurações do YARG. Adicione a pasta manualmente no YARG: {root}";
            return;
        }
        if (!YargSettingsFile.Contains(folders, root))
        {
            YargWarning = $"O YARG ainda não lê a pasta da biblioteca ({root}). As músicas instaladas não vão aparecer no jogo.";
            CanFixYarg = true;
        }
    }

    [RelayCommand]
    private void AddLibraryToYarg()
    {
        var root = Services.Settings.Current.LibraryRoot;
        if (string.IsNullOrWhiteSpace(root) || Services.YargData is not { } yarg) return;
        var change = YargSettingsFile.AddSongFolder(yarg.SettingsFile, root, YargLocator.IsRunning);
        _main.Notices.Show(YargSettingsFile.Describe(change),
            change is SongFolderChange.Added or SongFolderChange.AlreadyPresent ? NoticeKind.Success : NoticeKind.Warning);
        Refresh();
    }

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private async Task Play()
    {
        var s = Services.Settings.Current;
        var result = GameLauncher.Launch(s.YargExePath, s.YargArguments);
        if (!result.Started || result.Process is null)
        {
            _main.Notices.Show(result.Error ?? "Não foi possível abrir o YARG.", NoticeKind.Warning);
            return;
        }
        Services.Settings.Update(x => x.LastGameLaunch = DateTime.UtcNow);
        IsGameRunning = true;
        CanPlay = false;
        if (s.MinimizeToTrayOnPlay) _main.RequestMinimize();

        using var process = result.Process;
        try
        {
            await process.WaitForExitAsync();
        }
        catch (InvalidOperationException) { }
        IsGameRunning = false;
        // O YARG grava badsongs.txt ao varrer as músicas: depois da partida, marcamos as rejeitadas.
        await Task.Run(Services.ApplyBadSongs);
        Refresh();
    }

    [RelayCommand]
    private void OpenLibraryFolder() => Shell.OpenFolder(Services.Settings.Current.LibraryRoot);

    [RelayCommand]
    private void Go(Section section) => _main.Section = section;
}

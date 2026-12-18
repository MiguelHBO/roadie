using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Roadie.App.Services;
using Roadie.Core.Game;
using Roadie.Core.Settings;
using Roadie.Sync;

namespace Roadie.App.ViewModels;

public sealed record Option<T>(T Value, string Label);

/// <summary>Configurações (seção 18.3-J). Cada alteração é gravada na hora.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        ExternalRoots = new ObservableCollection<string>(S.ExternalRoots);
        RefreshNetworks();
    }

    private AppServices Services => _main.Services;
    private AppSettings S => Services.Settings.Current;

    private void Set(Action<AppSettings> change, [CallerMemberName] string? name = null)
    {
        Services.Settings.Update(change);
        OnPropertyChanged(name);
    }

    private static string? PickFolder(string title, string? initial = null)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FolderName : null;
    }

    // ------------------------------------------------------------ Geral

    public IReadOnlyList<Option<string>> Themes { get; } =
        [new("Dark", "Escuro"), new("Light", "Claro"), new("System", "Igual ao Windows")];

    public string Theme
    {
        get => S.Theme;
        set
        {
            Set(s => s.Theme = value);
            App.ApplyTheme(value);
        }
    }

    public bool MinimizeOnPlay
    {
        get => S.MinimizeToTrayOnPlay;
        set => Set(s => s.MinimizeToTrayOnPlay = value);
    }

    // ------------------------------------------------------------ Jogo

    public string? YargExePath
    {
        get => S.YargExePath;
        set
        {
            Set(s => s.YargExePath = string.IsNullOrWhiteSpace(value) ? null : value.Trim());
            OnPropertyChanged(nameof(YargExeStatus));
            _main.Home.Refresh();
        }
    }

    public string YargExeStatus => YargLocator.IsValidExecutable(S.YargExePath) ? "YARG.exe encontrado." : "YARG.exe não encontrado neste caminho.";

    public string YargArguments
    {
        get => S.YargArguments;
        set => Set(s => s.YargArguments = value ?? "");
    }

    public IReadOnlyList<string> Channels => YargPaths.Channels;

    public string YargChannel
    {
        get => S.YargChannel;
        set
        {
            Set(s => s.YargChannel = value);
            OnPropertyChanged(nameof(YargDataFolder));
            OnPropertyChanged(nameof(YargSongFolders));
            _main.Home.Refresh();
        }
    }

    public string YargDataFolder => Services.YargData?.DataFolder ?? "Não encontrada (abra o YARG uma vez).";

    public string YargSongFolders
    {
        get
        {
            if (Services.YargData is not { } yarg || !File.Exists(yarg.SettingsFile)) return "—";
            var folders = YargSettingsFile.ReadSongFolders(yarg.SettingsFile);
            return folders is null ? "Formato desconhecido" : folders.Count == 0 ? "Nenhuma" : string.Join(Environment.NewLine, folders);
        }
    }

    [RelayCommand]
    private void BrowseYarg()
    {
        var dialog = new OpenFileDialog { Title = "Selecione o YARG.exe", Filter = "YARG|YARG.exe|Programas|*.exe" };
        if (dialog.ShowDialog(Application.Current.MainWindow) == true) YargExePath = dialog.FileName;
    }

    [RelayCommand]
    private async Task DetectYarg()
    {
        var found = await Task.Run(YargLocator.FindExecutables);
        if (found.Count == 0)
        {
            _main.Notices.Show("Nenhuma instalação do YARG encontrada. Indique o YARG.exe manualmente.", NoticeKind.Warning);
            return;
        }
        YargExePath = found[0];
        _main.Notices.Show($"YARG encontrado: {found[0]}", NoticeKind.Success);
    }

    [RelayCommand]
    private void AddLibraryToYarg()
    {
        _main.Home.AddLibraryToYargCommand.Execute(null);
        OnPropertyChanged(nameof(YargSongFolders));
    }

    [RelayCommand]
    private void OpenYargData() => Shell.OpenFolder(Services.YargData?.DataFolder);

    // ------------------------------------------------------------ Loja

    public IReadOnlyList<Option<string>> StorePages { get; } =
    [
        new("https://rhythmverse.co/songfiles/game/rb3xbox", "Rock Band 3 (Xbox 360) — CON"),
        new("https://rhythmverse.co/songfiles/game/yarg", "YARG"),
        new("https://rhythmverse.co/songfiles/game/chm", "Clone Hero"),
        new("https://rhythmverse.co/", "Página inicial do RhythmVerse"),
    ];

    public string StoreHomeUrl
    {
        get => S.StoreHomeUrl;
        set => Set(s => s.StoreHomeUrl = value);
    }

    [RelayCommand]
    private async Task ClearBrowsingData()
    {
        if (!Ui.Confirm("Apagar cookies, logins e cache do navegador da Loja?", "Limpar dados de navegação")) return;
        try
        {
            if (_main.Store.ClearBrowsingDataHandler is { } clear) await clear();
            else if (Directory.Exists(Services.Paths.WebView2)) Directory.Delete(Services.Paths.WebView2, recursive: true);
            _main.Notices.Show("Dados de navegação apagados.", NoticeKind.Success);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException)
        {
            _main.Notices.Show("Não foi possível apagar os dados de navegação: " + ex.Message, NoticeKind.Error);
        }
    }

    public bool WatchFolderEnabled
    {
        get => S.WatchFolderEnabled;
        set
        {
            if (value)
            {
                var folder = S.WatchFolder;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    folder = PickFolder("Pasta a monitorar (por exemplo, Downloads)", DefaultDownloads());
                    if (folder is null) { OnPropertyChanged(); return; }
                }
                if (!Ui.Confirm($"Monitorar a pasta \"{folder}\"?\n\nQuando aparecer um arquivo que parece música (.zip, .rar, .7z, .sng ou *_rb3con), o Roadie vai perguntar se você quer importá-lo. Nada é importado sem confirmação.",
                        "Pasta monitorada"))
                {
                    OnPropertyChanged();
                    return;
                }
                Services.Settings.Update(s => { s.WatchFolder = folder; s.WatchFolderEnabled = true; });
                OnPropertyChanged(nameof(WatchFolder));
                OnPropertyChanged();
                return;
            }
            Set(s => s.WatchFolderEnabled = false);
        }
    }

    public string? WatchFolder => S.WatchFolder;

    [RelayCommand]
    private void BrowseWatchFolder()
    {
        var folder = PickFolder("Pasta a monitorar", S.WatchFolder ?? DefaultDownloads());
        if (folder is null) return;
        Services.Settings.Update(s => s.WatchFolder = folder);
        OnPropertyChanged(nameof(WatchFolder));
    }

    private static string DefaultDownloads() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    // ------------------------------------------------------------ Conversão

    public IReadOnlyList<Option<InstallMode>> InstallModes { get; } =
    [
        new(InstallMode.Convert, "Converter para o formato de PC (recomendado)"),
        new(InstallMode.KeepCon, "Manter o CON como está (o YARG lê CON)"),
        new(InstallMode.Ask, "Perguntar a cada download"),
    ];

    public InstallMode InstallMode
    {
        get => S.InstallMode;
        set => Set(s => s.InstallMode = value);
    }

    public IReadOnlyList<Option<AudioMode>> AudioModes { get; } =
    [
        new(AudioMode.Stems, "Faixas separadas por instrumento (stems)"),
        new(AudioMode.Stereo, "Uma mistura estéreo única (arquivos menores)"),
    ];

    public AudioMode AudioMode
    {
        get => S.AudioMode;
        set => Set(s => s.AudioMode = value);
    }

    public int AudioQuality
    {
        get => S.AudioQuality;
        set
        {
            Set(s => s.AudioQuality = Math.Clamp(value, 1, 10));
            OnPropertyChanged(nameof(AudioQualityLabel));
        }
    }

    public string AudioQualityLabel => $"Opus {64 + (S.AudioQuality - 1) * 16} kbps por faixa estéreo";

    public bool WriteHopoThreshold
    {
        get => S.WriteHopoThreshold;
        set => Set(s => s.WriteHopoThreshold = value);
    }

    public bool UseSubgenre
    {
        get => S.UseSubgenre;
        set => Set(s => s.UseSubgenre = value);
    }

    public IReadOnlyList<int> ParallelOptions { get; } = [1, 2, 3, 4];

    public int MaxParallelConversions
    {
        get => S.MaxParallelConversions;
        set => Set(s => s.MaxParallelConversions = value);
    }

    public IReadOnlyList<Option<OriginalsPolicy>> OriginalsPolicies { get; } =
    [
        new(OriginalsPolicy.Keep30Days, "Guardar por 30 dias"),
        new(OriginalsPolicy.Keep, "Guardar sempre"),
        new(OriginalsPolicy.Discard, "Apagar depois de instalar"),
    ];

    public OriginalsPolicy OriginalsPolicy
    {
        get => S.OriginalsPolicy;
        set => Set(s => s.OriginalsPolicy = value);
    }

    public string OriginalsFolder => Services.Paths.Originals;

    [RelayCommand]
    private void BrowseOriginals()
    {
        var folder = PickFolder("Pasta para guardar os arquivos originais", Services.Paths.Originals);
        if (folder is null) return;
        Services.Settings.Update(s => s.OriginalsFolder = folder);
        Services.Paths.Originals = folder;
        Directory.CreateDirectory(folder);
        OnPropertyChanged(nameof(OriginalsFolder));
    }

    public string EngineInfo => Services.ConverterAvailable
        ? $"Motor de conversão: {Services.Engine.Name} {Services.Engine.Version} (processo separado, áudio em Opus)"
        : "Motor de conversão não encontrado — a pasta \"converter\" está faltando.";

    // ------------------------------------------------------------ Biblioteca

    public string? LibraryRoot => S.LibraryRoot;

    public ObservableCollection<string> ExternalRoots { get; }

    [RelayCommand]
    private async Task ChangeLibraryRoot()
    {
        var folder = PickFolder("Nova pasta da biblioteca", S.LibraryRoot);
        if (folder is null || string.Equals(folder, S.LibraryRoot, StringComparison.OrdinalIgnoreCase)) return;
        if (!Ui.Confirm($"Usar \"{folder}\" para as próximas instalações?\n\nAs músicas já instaladas não são movidas; a pasta antiga continua na biblioteca como pasta externa. Lembre-se de adicionar a nova pasta ao YARG.",
                "Mudar a pasta da biblioteca"))
            return;
        var old = S.LibraryRoot;
        Directory.CreateDirectory(folder);
        Services.Settings.Update(s =>
        {
            s.LibraryRoot = folder;
            if (old is not null && !s.ExternalRoots.Contains(old, StringComparer.OrdinalIgnoreCase)) s.ExternalRoots.Add(old);
        });
        ExternalRoots.Clear();
        foreach (var root in S.ExternalRoots) ExternalRoots.Add(root);
        OnPropertyChanged(nameof(LibraryRoot));
        _main.Home.Refresh();
        await _main.Library.RescanAsync(quiet: false);
    }

    [RelayCommand]
    private async Task AddExternalRoot()
    {
        var folder = PickFolder("Pasta de músicas que você já tem");
        if (folder is null || S.ExternalRoots.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
        Services.Settings.Update(s => s.ExternalRoots.Add(folder));
        ExternalRoots.Add(folder);
        await _main.Library.RescanAsync(quiet: false);
    }

    [RelayCommand]
    private async Task RemoveExternalRoot(string? folder)
    {
        if (folder is null) return;
        Services.Settings.Update(s => s.ExternalRoots.RemoveAll(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase)));
        ExternalRoots.Remove(folder);
        // As músicas da pasta saem do índice (os arquivos não são tocados).
        foreach (var song in Services.Library.GetAll().Where(s => s.Root is not null && string.Equals(s.Root, folder, StringComparison.OrdinalIgnoreCase)))
            Services.Library.Remove(song, NoTrash.Instance);
        await _main.Library.ReloadAsync();
    }

    [RelayCommand]
    private async Task RevalidateHashes()
    {
        if (!Ui.Confirm("Recalcular a identidade (hash) de todas as músicas? Em bibliotecas grandes isso pode levar vários minutos.", "Revalidar hashes"))
            return;
        Services.HashCache.Clear();
        await _main.Library.RescanAsync(quiet: false);
    }

    [RelayCommand]
    private void OpenLibraryRoot() => Shell.OpenFolder(S.LibraryRoot);

    // ------------------------------------------------------------ Sala e rede

    public string Nickname
    {
        get => S.Nickname;
        set => Set(s => s.Nickname = string.IsNullOrWhiteSpace(value) ? Environment.UserName : value.Trim());
    }

    public string SyncPort
    {
        get => S.SyncPort.ToString();
        set
        {
            if (int.TryParse(value, out var port) && port is >= 1024 and <= 65535) Set(s => s.SyncPort = port);
            else OnPropertyChanged();
        }
    }

    [ObservableProperty]
    private IReadOnlyList<Option<string>> _networks = [];

    public string SyncBindAddress
    {
        get => S.SyncBindAddress ?? "";
        set => Set(s => s.SyncBindAddress = string.IsNullOrWhiteSpace(value) ? null : value);
    }

    [RelayCommand]
    private void RefreshNetworks()
    {
        var list = new List<Option<string>> { new("", "Automático (primeira VPN encontrada)") };
        list.AddRange(NetworkHelper.LocalAddresses().Select(a => new Option<string>(a.Address.ToString(), a.ToString())));
        var configured = S.SyncBindAddress;
        if (!string.IsNullOrWhiteSpace(configured) && list.All(o => o.Value != configured))
            list.Add(new Option<string>(configured, $"{configured} (indisponível agora)"));
        Networks = list;
        OnPropertyChanged(nameof(SyncBindAddress));
    }

    [RelayCommand]
    private Task RestartServer() => _main.Room.RestartServerAsync();

    public bool AnnounceOriginUrl
    {
        get => S.AnnounceOriginUrl;
        set => Set(s => s.AnnounceOriginUrl = value);
    }

    public bool IncludeExternalRootsInSync
    {
        get => S.IncludeExternalRootsInSync;
        set => Set(s => s.IncludeExternalRootsInSync = value);
    }

    public bool DontAskAboutExclusives
    {
        get => S.DontAskAboutExclusives;
        set => Set(s => s.DontAskAboutExclusives = value);
    }

    // ------------------------------------------------------------ Avançado

    public string DataFolder => Services.Paths.Root;
    public string Version => AppServices.Version;

    [RelayCommand]
    private void OpenDataFolder() => Shell.OpenFolder(Services.Paths.Root);

    [RelayCommand]
    private void OpenLogs() => Shell.OpenFolder(Services.Paths.Logs);

    /// <summary>Remover uma pasta externa só tira as músicas do índice; nada vai para a Lixeira.</summary>
    private sealed class NoTrash : Roadie.Core.Library.ITrash
    {
        public static readonly NoTrash Instance = new();
        public void Delete(string path) { }
    }
}

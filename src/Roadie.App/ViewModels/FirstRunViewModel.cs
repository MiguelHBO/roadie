using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Roadie.App.Services;
using Roadie.Core.Game;
using Roadie.Core.Library;
using Roadie.Core.Settings;

namespace Roadie.App.ViewModels;

/// <summary>Assistente da primeira execução (seção 18.3-A).</summary>
public sealed partial class FirstRunViewModel : ObservableObject
{
    public const int LastStep = 4;
    private readonly AppServices _services;

    public FirstRunViewModel(AppServices services)
    {
        _services = services;
        var s = services.Settings.Current;
        _yargExe = s.YargExePath;
        _libraryRoot = s.LibraryRoot ?? SuggestLibraryRoot();
        _nickname = s.Nickname;
        _installMode = s.InstallMode;
        _ = DetectYargAsync();
        UpdateLibraryInfo();
        UpdateYargData();
    }

    public event Action? Completed;

    /// <summary>Mensagem para mostrar depois (ex.: resultado de adicionar a pasta ao YARG).</summary>
    public string? ResultMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack), nameof(IsLastStep), nameof(StepTitle), nameof(StepNumber))]
    private int _step;

    public bool CanGoBack => Step > 0;
    public bool IsLastStep => Step == LastStep;
    public string StepNumber => $"Passo {Step + 1} de {LastStep + 1}";

    public string StepTitle => Step switch
    {
        0 => "Onde está o YARG?",
        1 => "Onde guardar as músicas?",
        2 => "Ligar a biblioteca ao YARG",
        3 => "Músicas de console (CON)",
        _ => "Sala com amigos (opcional)",
    };

    [ObservableProperty] private string? _error;

    // ---- passo 1: YARG

    public ObservableCollection<string> YargCandidates { get; } = [];

    [ObservableProperty] private bool _isSearchingYarg;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YargStatus))]
    private string? _yargExe;

    public string YargStatus => YargLocator.IsValidExecutable(YargExe)
        ? "YARG.exe encontrado."
        : "Sem o YARG.exe você ainda pode baixar e organizar músicas; indique o jogo depois em Configurações.";

    private async Task DetectYargAsync()
    {
        IsSearchingYarg = true;
        try
        {
            var found = await Task.Run(YargLocator.FindExecutables);
            foreach (var exe in found) YargCandidates.Add(exe);
            if (!YargLocator.IsValidExecutable(YargExe) && found.Count > 0) YargExe = found[0];
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falha ao procurar o YARG");
        }
        finally
        {
            IsSearchingYarg = false;
        }
    }

    [RelayCommand]
    private void BrowseYarg()
    {
        var dialog = new OpenFileDialog { Title = "Selecione o YARG.exe", Filter = "YARG|YARG.exe|Programas|*.exe" };
        if (dialog.ShowDialog() == true) YargExe = dialog.FileName;
    }

    // ---- passo 2: biblioteca

    [ObservableProperty] private string _libraryRoot;
    [ObservableProperty] private string? _libraryInfo;
    [ObservableProperty] private string? _libraryWarning;

    partial void OnLibraryRootChanged(string value) => UpdateLibraryInfo();

    [RelayCommand]
    private void BrowseLibrary()
    {
        var dialog = new OpenFolderDialog { Title = "Pasta da biblioteca de músicas" };
        var parent = Path.GetDirectoryName(LibraryRoot);
        if (parent is not null && Directory.Exists(parent)) dialog.InitialDirectory = parent;
        if (dialog.ShowDialog() == true) LibraryRoot = dialog.FolderName;
    }

    private void UpdateLibraryInfo()
    {
        LibraryWarning = null;
        LibraryInfo = null;
        if (!TryFullPath(LibraryRoot, out var full)) return;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            if (drive.IsReady) LibraryInfo = $"Espaço livre em {drive.Name}: {Ui.Bytes(drive.AvailableFreeSpace)}. Uma música convertida ocupa em média 15–40 MB.";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { }
        LibraryWarning = CloudWarning(full);
    }

    private static bool TryFullPath(string? path, out string full)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            full = Path.GetFullPath(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string? CloudWarning(string path)
    {
        foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var dir = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(dir) && (path.Equals(dir, StringComparison.OrdinalIgnoreCase) || LibraryService.IsUnder(path, dir)))
                return "Esta pasta é sincronizada com o OneDrive: as músicas vão ocupar a nuvem e podem ficar \"somente online\", o que deixa o YARG lento. Prefira uma pasta fora do OneDrive.";
        }
        if (path.Contains("Dropbox", StringComparison.OrdinalIgnoreCase) || path.Contains("Google Drive", StringComparison.OrdinalIgnoreCase))
            return "Esta pasta parece sincronizada com a nuvem. Prefira uma pasta local.";
        return null;
    }

    public static string SuggestLibraryRoot()
    {
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Roadie", "Musicas");
        try
        {
            var system = Path.GetPathRoot(Environment.SystemDirectory);
            var best = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .OrderByDescending(d => d.AvailableFreeSpace)
                .FirstOrDefault();
            // Outro disco com bastante espaço é melhor que o do sistema.
            if (best is not null && !string.Equals(best.Name, system, StringComparison.OrdinalIgnoreCase)
                && best.AvailableFreeSpace > 20L * 1024 * 1024 * 1024)
                return Path.Combine(best.Name, "Roadie", "Musicas");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return home;
    }

    private string? ValidateLibrary()
    {
        if (!TryFullPath(LibraryRoot, out var full)) return "Informe um caminho completo, como D:\\Roadie\\Musicas.";
        if (LibraryService.IsUnder(full, _services.Paths.Root) || full.Equals(_services.Paths.Root, StringComparison.OrdinalIgnoreCase))
            return "Escolha uma pasta fora dos dados internos do Roadie.";
        if (YargLocator.IsValidExecutable(YargExe) && Path.GetDirectoryName(YargExe) is { } yargDir
            && (full.Equals(yargDir, StringComparison.OrdinalIgnoreCase) || LibraryService.IsUnder(full, yargDir)))
            return "Não use a pasta de instalação do YARG: ela é substituída quando o jogo é atualizado.";
        if (Path.GetPathRoot(full) is { } root && full.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "Use uma subpasta, não a raiz do disco.";
        return null;
    }

    // ---- passo 3: YARG settings

    [ObservableProperty] private string _yargDataInfo = "";
    [ObservableProperty] private bool _canAddToYarg;
    [ObservableProperty] private bool _addToYarg = true;

    private void UpdateYargData()
    {
        var yarg = _services.YargData;
        if (yarg is null || !File.Exists(yarg.SettingsFile))
        {
            CanAddToYarg = false;
            AddToYarg = false;
            YargDataInfo = "As configurações do YARG ainda não existem (o jogo nunca foi aberto neste computador). "
                           + "Depois de abrir o YARG uma vez, use o aviso na tela Início para adicionar a pasta — ou adicione-a manualmente em Settings → Songs no jogo.";
            return;
        }
        CanAddToYarg = true;
        var folders = YargSettingsFile.ReadSongFolders(yarg.SettingsFile);
        YargDataInfo = $"Configurações do YARG: {yarg.SettingsFile}" + Environment.NewLine
                       + (folders is { Count: > 0 } ? "Pastas de músicas atuais: " + string.Join("; ", folders) : "Nenhuma pasta de músicas configurada ainda.")
                       + Environment.NewLine + "O Roadie faz uma cópia de segurança do arquivo antes de alterar. Feche o YARG antes de concluir.";
    }

    // ---- passo 4: conversão

    [ObservableProperty] private InstallMode _installMode;

    public IReadOnlyList<Option<InstallMode>> InstallModes { get; } =
    [
        new(InstallMode.Convert, "Converter para o formato de PC (recomendado): pasta com song.ini, notes.mid e áudio Opus."),
        new(InstallMode.KeepCon, "Manter o CON como está: o YARG lê CON diretamente, mas não abre CON com áudio criptografado."),
        new(InstallMode.Ask, "Perguntar a cada download."),
    ];

    // ---- passo 5: sala

    [ObservableProperty] private string _nickname;

    // ---- navegação

    [RelayCommand]
    private void Next()
    {
        Error = Step == 1 ? ValidateLibrary() : null;
        if (Error is not null) return;
        if (Step == 1) UpdateYargData();
        if (Step < LastStep) Step++;
    }

    [RelayCommand]
    private void Back()
    {
        Error = null;
        if (Step > 0) Step--;
    }

    [RelayCommand]
    private void Finish()
    {
        Error = ValidateLibrary();
        if (Error is not null)
        {
            Step = 1;
            return;
        }
        var root = Path.GetFullPath(LibraryRoot);
        try
        {
            Directory.CreateDirectory(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"Não foi possível criar a pasta: {ex.Message}";
            Step = 1;
            return;
        }

        _services.Settings.Update(s =>
        {
            s.YargExePath = YargLocator.IsValidExecutable(YargExe) ? YargExe : null;
            s.LibraryRoot = root;
            s.InstallMode = InstallMode;
            s.Nickname = string.IsNullOrWhiteSpace(Nickname) ? Environment.UserName : Nickname.Trim();
            s.FirstRunCompleted = true;
        });

        if (AddToYarg && CanAddToYarg && _services.YargData is { } yarg)
        {
            var change = YargSettingsFile.AddSongFolder(yarg.SettingsFile, root, YargLocator.IsRunning);
            ResultMessage = YargSettingsFile.Describe(change);
        }
        Completed?.Invoke();
    }
}

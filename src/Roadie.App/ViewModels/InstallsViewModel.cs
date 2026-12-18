using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Roadie.App.Services;
using Roadie.Core.Pipeline;
using Roadie.Core.Settings;

namespace Roadie.App.ViewModels;

public sealed partial class InstallsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Dictionary<string, JobViewModel> _byId = new();

    public InstallsViewModel(MainViewModel main)
    {
        _main = main;
        foreach (var job in Pipeline.Jobs)
        {
            var vm = new JobViewModel(this, job);
            _byId[job.Id] = vm;
            Jobs.Add(vm);
        }

        View = CreateView(o => MatchesFilter((JobViewModel)o));
        StoreDownloads = CreateView(o => ((JobViewModel)o).Source == JobSource.Store);
        Recount();

        Pipeline.JobChanged += job => Ui.Post(() => OnJobChanged(job));
        Pipeline.JobFinished += job => Ui.Post(() => OnJobFinished(job));
    }

    internal InstallPipeline Pipeline => _main.Services.Pipeline;

    public ObservableCollection<JobViewModel> Jobs { get; } = [];

    /// <summary>Fila completa com o filtro escolhido.</summary>
    public ListCollectionView View { get; }

    /// <summary>Só os downloads da Loja (painel lateral do navegador).</summary>
    public ListCollectionView StoreDownloads { get; }

    public IReadOnlyList<string> Filters { get; } = ["Todos", "Em andamento", "Aguardando decisão", "Concluídos", "Com erro"];

    [ObservableProperty]
    private string _filter = "Todos";

    [ObservableProperty]
    private int _activeCount;

    [ObservableProperty]
    private int _decisionCount;

    [ObservableProperty]
    private int _errorCount;

    public string Summary =>
        Jobs.Count == 0
            ? "Nenhuma instalação ainda. Baixe músicas na Loja, importe arquivos ou arraste-os para a janela."
            : $"{ActiveCount} em andamento · {DecisionCount} aguardando decisão · {ErrorCount} com erro · {Jobs.Count} no total";

    partial void OnFilterChanged(string value) => View.Refresh();

    private ListCollectionView CreateView(Predicate<object> filter)
    {
        var view = new ListCollectionView(Jobs) { Filter = filter, IsLiveFiltering = true };
        view.LiveFilteringProperties.Add(nameof(JobViewModel.FilterKey));
        return view;
    }

    private bool MatchesFilter(JobViewModel job) => Filter switch
    {
        "Em andamento" => job.FilterKey == "active",
        "Aguardando decisão" => job.FilterKey == "decision",
        "Concluídos" => job.FilterKey == "done",
        "Com erro" => job.FilterKey == "error",
        _ => true,
    };

    private void OnJobChanged(InstallJob job)
    {
        if (!_byId.TryGetValue(job.Id, out var vm))
        {
            vm = new JobViewModel(this, job);
            _byId[job.Id] = vm;
            Jobs.Insert(0, vm);
        }
        var before = vm.State;
        vm.Update(job);
        if (before != vm.State)
        {
            Recount();
            if (vm.State == JobState.AwaitingDecision)
                _main.Notices.Show($"{vm.Name}: {vm.DecisionMessage}", NoticeKind.Warning,
                    ("Decidir", () => { Filter = "Todos"; _main.Section = Section.Installs; }));
        }
    }

    private void OnJobFinished(InstallJob job)
    {
        if (!_byId.TryGetValue(job.Id, out var vm)) return;
        vm.Update(job);
        Recount();
        switch (job.State)
        {
            case JobState.Installed:
                _main.Notices.Show($"Instalada: {vm.Name}", NoticeKind.Success,
                    ("Ver na biblioteca", () => _main.Section = Section.Library));
                break;
            case JobState.Failed:
                _main.Notices.Show($"Erro em {vm.Name}: {job.ErrorMessage}", NoticeKind.Error,
                    ("Ver", () => { Filter = "Com erro"; _main.Section = Section.Installs; }));
                break;
            case JobState.Quarantined:
            case JobState.Unsupported:
                _main.Notices.Show($"{vm.Name}: {job.ErrorMessage}", NoticeKind.Warning,
                    ("Ver", () => _main.Section = Section.Installs));
                break;
        }
    }

    private void Recount()
    {
        ActiveCount = Jobs.Count(j => j.FilterKey == "active");
        DecisionCount = Jobs.Count(j => j.FilterKey == "decision");
        ErrorCount = Jobs.Count(j => j.FilterKey == "error");
        OnPropertyChanged(nameof(Summary));
    }

    // ------------------------------------------------------------ ações

    public void Import(IEnumerable<string> paths, JobSource source = JobSource.Import)
    {
        int count = 0;
        foreach (var path in paths)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) continue;
            try
            {
                Pipeline.Import(path, source);
                count++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _main.Notices.Show($"Não foi possível importar {Path.GetFileName(path)}: {ex.Message}", NoticeKind.Error);
            }
        }
        if (count > 0) _main.Section = Section.Installs;
    }

    [RelayCommand]
    private void ImportFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Importar músicas",
            Multiselect = true,
            Filter = "Músicas e pacotes|*.zip;*.rar;*.7z;*.sng;*_rb3con;*.*|Todos os arquivos|*.*",
        };
        if (dialog.ShowDialog(Application.Current.MainWindow) == true) Import(dialog.FileNames);
    }

    [RelayCommand]
    private void ImportFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Importar pastas de músicas", Multiselect = true };
        if (dialog.ShowDialog(Application.Current.MainWindow) == true) Import(dialog.FolderNames);
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var job in Jobs.Where(j => j.State is JobState.Installed or JobState.Skipped or JobState.Cancelled).ToList())
            Remove(job);
    }

    [RelayCommand]
    private void OpenQueue() => _main.Section = Section.Installs;

    internal void Cancel(JobViewModel job)
    {
        // Download em andamento: quem cancela é o navegador ou a transferência; o pipeline recebe o aviso depois.
        if (job.State == JobState.Downloading && _main.Downloads.TryCancel(job.Id)) return;
        Pipeline.Cancel(job.Id);
    }

    internal void Resolve(JobViewModel job, string optionId)
    {
        try
        {
            Pipeline.Resolve(job.Id, optionId);
        }
        catch (ArgumentException ex)
        {
            _main.Notices.Show(ex.Message, NoticeKind.Error);
        }
    }

    internal void Retry(JobViewModel job, InstallMode? mode) => Pipeline.Retry(job.Id, mode);

    /// <summary>Página de origem (RhythmVerse) abre na própria Loja.</summary>
    internal void OpenPage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        _main.Store.Navigate(url);
        _main.Section = Section.Store;
    }

    internal void Remove(JobViewModel job)
    {
        Pipeline.Remove(job.Id);
        if (Pipeline.Get(job.Id) is not null) return;
        _byId.Remove(job.Id);
        Jobs.Remove(job);
        Recount();
    }

    internal void ShowLog(JobViewModel job)
    {
        var text = new StringBuilder();
        var current = Pipeline.Get(job.Id);
        text.AppendLine($"{job.Name}");
        text.AppendLine($"Origem: {job.SourceLabel}");
        if (current?.SourceUrl is { } url) text.AppendLine($"Arquivo: {url}");
        if (current?.PageUrl is { } page) text.AppendLine($"Página: {page}");
        if (current?.DetectedType is { } type) text.AppendLine($"Tipo detectado: {type}");
        if (current?.Engine is { } engine) text.AppendLine($"Motor: {engine} {current.EngineVersion}");
        text.AppendLine();
        foreach (var (at, level, message) in _main.Services.Jobs.Events(job.Id))
            text.AppendLine($"{at.ToLocalTime():dd/MM HH:mm:ss}  {level,-5}  {message}");
        if (current is not null)
        {
            foreach (var warning in current.Warnings.ToArray()) text.AppendLine($"Aviso: {warning}");
            foreach (var file in current.DangerousFiles.ToArray()) text.AppendLine($"Arquivo perigoso descartado: {file}");
            foreach (var r in current.Results.ToArray())
                text.AppendLine($"Resultado: {r.Action} — {r.Title ?? r.Key}{(r.Message is null ? "" : " — " + r.Message)}{(r.Path is null ? "" : " → " + r.Path)}");
        }

        var window = new Window
        {
            Title = "Registro da instalação",
            Owner = Application.Current.MainWindow,
            Width = 760,
            Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (System.Windows.Media.Brush?)Application.Current.TryFindResource("ApplicationBackgroundBrush"),
            Content = new TextBox
            {
                Text = text.ToString(),
                IsReadOnly = true,
                FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(12),
            },
        };
        window.ShowDialog();
    }
}

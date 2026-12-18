using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Roadie.App.Services;
using Roadie.Core.Pipeline;
using Roadie.Core.Settings;

namespace Roadie.App.ViewModels;

public sealed record DecisionOptionViewModel(string Label, IRelayCommand Command, bool IsPrimary);

/// <summary>Uma linha da fila de instalações.</summary>
public sealed partial class JobViewModel : ObservableObject
{
    private readonly InstallsViewModel _owner;
    private string? _decisionKey;
    private string? _openPath;
    private string? _pageUrl;

    public JobViewModel(InstallsViewModel owner, InstallJob job)
    {
        _owner = owner;
        Id = job.Id;
        Source = job.Source;
        CreatedAt = job.CreatedAt.ToLocalTime();
        Update(job);
    }

    public string Id { get; }
    public JobSource Source { get; }
    public DateTime CreatedAt { get; }

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _sourceLabel = "";
    [ObservableProperty] private JobState _state;
    [ObservableProperty] private string _stateLabel = "";
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string? _errorText;
    [ObservableProperty] private string? _detail;
    [ObservableProperty] private string? _decisionMessage;
    [ObservableProperty] private bool _canCancel;
    [ObservableProperty] private bool _canRetry;
    [ObservableProperty] private bool _canRetryAsCon;
    [ObservableProperty] private bool _canOpen;
    [ObservableProperty] private bool _canOpenPage;
    [ObservableProperty] private bool _canRemove;
    /// <summary>active, decision, done ou error (filtros e cor do estado).</summary>
    [ObservableProperty] private string _filterKey = "active";

    public ObservableCollection<DecisionOptionViewModel> DecisionOptions { get; } = [];

    internal void Update(InstallJob job)
    {
        JobResultItem[] results;
        string[] warnings;
        try
        {
            // O job é alterado em outra thread; uma cópia rápida basta (o próximo aviso corrige o resto).
            results = job.Results.ToArray();
            warnings = job.Warnings.ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return;
        }

        var installed = results.Where(r => r.Action is "installed" or "replaced" or "skipped").ToList();
        Name = installed.Count == 1 && installed[0].Title is { } title
            ? (installed[0].Artist is { } artist ? $"{title} — {artist}" : title)
            : installed.Count > 1 ? $"{job.OriginalName} ({installed.Count} músicas)" : job.OriginalName;
        SourceLabel = job.SourceLabel;
        State = job.State;
        StateLabel = job.StateLabel;
        Stage = job.State is JobState.Downloading or JobState.Analyzing or JobState.Extracting or JobState.Converting
            or JobState.Validating or JobState.Installing ? job.Stage : "";

        bool terminal = job.IsTerminal;
        IsActive = !terminal && job.State != JobState.AwaitingDecision;
        Progress = Math.Round(job.Progress * 100, 1);
        IsIndeterminate = IsActive && job.Progress <= 0.001;
        ErrorText = job.State is JobState.Failed or JobState.Quarantined or JobState.Unsupported ? job.ErrorMessage : null;

        var detail = new List<string>();
        if (job.State == JobState.Downloading)
            detail.Add(job.TotalBytes is > 0 ? $"{Ui.Bytes(job.BytesReceived)} de {Ui.Bytes(job.TotalBytes.Value)}" : Ui.Bytes(job.BytesReceived));
        if (terminal && installed.Count > 1)
            detail.Add(string.Join(", ", installed.Take(6).Select(r => r.Title ?? Path.GetFileName(r.Path) ?? r.Key))
                       + (installed.Count > 6 ? $" e mais {installed.Count - 6}" : ""));
        var failed = results.Where(r => r.Action == "failed").ToList();
        if (failed.Count > 0 && job.State != JobState.Failed)
            detail.Add($"{failed.Count} com erro: {failed[0].Title ?? failed[0].Key} — {failed[0].Message}");
        if (warnings.Length > 0) detail.Add(warnings.Length == 1 ? $"Aviso: {warnings[0]}" : $"{warnings.Length} avisos (veja o registro)");
        Detail = detail.Count > 0 ? string.Join("  ·  ", detail) : null;

        FilterKey = job.State switch
        {
            JobState.AwaitingDecision => "decision",
            JobState.Failed or JobState.Quarantined or JobState.Unsupported => "error",
            _ when terminal => "done",
            _ => "active",
        };

        CanCancel = !terminal;
        CanRetry = job.State is JobState.Failed && job.ErrorCode is not ("DOWNLOAD_FAILED" or "DOWNLOAD_INTERRUPTED");
        CanRetryAsCon = job.State is JobState.Failed && job.CanInstallAsCon;
        _openPath = installed.Select(r => r.Path).FirstOrDefault(p => p is not null && (File.Exists(p) || Directory.Exists(p)));
        CanOpen = job.State is JobState.Installed or JobState.Skipped && _openPath is not null;
        _pageUrl = job.PageUrl;
        CanOpenPage = _pageUrl is not null;
        CanRemove = terminal || job.State == JobState.AwaitingDecision;

        var decision = job.State == JobState.AwaitingDecision ? job.Decision : null;
        DecisionMessage = decision?.Message;
        var key = decision is null ? null : decision.Key + "|" + decision.Kind;
        if (key != _decisionKey)
        {
            _decisionKey = key;
            DecisionOptions.Clear();
            if (decision is not null)
            {
                bool first = true;
                foreach (var option in decision.Options.ToArray())
                {
                    var id = option.Id;
                    DecisionOptions.Add(new DecisionOptionViewModel(option.Label, new RelayCommand(() => _owner.Resolve(this, id)), first));
                    first = false;
                }
            }
        }
    }

    [RelayCommand]
    private void Cancel() => _owner.Cancel(this);

    [RelayCommand]
    private void Retry() => _owner.Retry(this, null);

    [RelayCommand]
    private void RetryAsCon() => _owner.Retry(this, InstallMode.KeepCon);

    [RelayCommand]
    private void Open() => Shell.OpenFolder(_openPath);

    [RelayCommand]
    private void OpenPage() => _owner.OpenPage(_pageUrl);

    [RelayCommand]
    private void ShowLog() => _owner.ShowLog(this);

    [RelayCommand]
    private void Remove() => _owner.Remove(this);
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Roadie.App.Services;
using Roadie.Core.Data;
using Roadie.Core.Pipeline;
using Roadie.Sync;

namespace Roadie.App.ViewModels;

public sealed class PeerItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Endpoint { get; init; }
    public bool IsOnline { get; init; }
    public string StatusLabel { get; init; } = "";
    public string? Counts { get; init; }
    public string? LastSeen { get; init; }
}

public sealed partial class ExclusiveItem : ObservableObject
{
    public ExclusiveItem(ExclusiveSong source)
    {
        Source = source;
        _status = source.Status;
    }

    public ExclusiveSong Source { get; }
    public string ContentId => Source.Song.ContentId;
    public string Title => Source.Song.DisplayTitle;
    public string Artist => Source.Song.Artist ?? "—";
    public string Format => Source.Song.FormatLabel;
    public string? CoverPath => Source.Song.CoverPath;
    public string? MatchText => Source.ProbableMatchPeers.Count == 0 ? null
        : $"{string.Join(", ", Source.ProbableMatchPeers)} tem uma versão parecida";

    [ObservableProperty] private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    private PermissionStatus _status;

    public string StatusLabel => Status switch
    {
        PermissionStatus.Authorized => "Compartilhada",
        PermissionStatus.Denied => "Não compartilhada",
        PermissionStatus.Revoked => "Revogada",
        _ => "Aguardando sua decisão",
    };
}

public sealed partial class MissingItem : ObservableObject
{
    public MissingItem(MissingSong source) => Source = source;

    public MissingSong Source { get; }
    public string ContentId => Source.Item.ContentId;
    public string Title => Source.Item.DisplayTitle;
    public string Artist => Source.Item.Artist ?? "—";
    public string? Charter => Source.Item.Charter;
    public string Size => Ui.Bytes(Source.Item.TotalBytes);
    public string OfferedBy => "De: " + string.Join(", ", Source.OfferedBy.Select(p => p.DisplayName));
    public string? OriginUrl => Source.Item.OriginUrl;
    public bool HasOrigin => !string.IsNullOrWhiteSpace(Source.Item.OriginUrl);
    public string? LocalMatch => Source.LocalProbableMatch is { } m ? $"Você já tem uma versão parecida: {m.DisplayTitle}" : null;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isQueued;
}

public sealed partial class TransferItem : ObservableObject
{
    private readonly RoomViewModel _owner;
    private long _lastDone;
    private DateTime _lastAt = DateTime.UtcNow;

    public TransferItem(RoomViewModel owner, TransferInfo info)
    {
        _owner = owner;
        ContentId = info.ContentId;
        Title = info.Title;
        Update(info);
    }

    public string ContentId { get; }
    public string Title { get; }
    /// <summary>Job de instalação criado quando o download começou.</summary>
    public string? JobId { get; private set; }

    [ObservableProperty] private string _peerName = "";
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _sizeText = "";
    [ObservableProperty] private string? _error;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel;

    internal void Update(TransferInfo info)
    {
        PeerName = info.PeerName;
        JobId = info.JobId ?? JobId;
        State = info.State;
        Progress = Math.Round(info.Progress * 100, 1);
        Error = info.Error;
        var now = DateTime.UtcNow;
        var seconds = (now - _lastAt).TotalSeconds;
        string speed = "";
        if (seconds >= 0.5 && info.Done > _lastDone)
        {
            speed = $" · {Ui.Bytes((long)((info.Done - _lastDone) / seconds))}/s";
            _lastDone = info.Done;
            _lastAt = now;
        }
        SizeText = info.Total > 0 ? $"{Ui.Bytes(info.Done)} de {Ui.Bytes(info.Total)}{speed}" : Ui.Bytes(info.Done);
        CanCancel = info.State is "Na fila" or "Baixando";
    }

    /// <summary>Depois de recebida, a música segue o estado da instalação (antes ficava em "instalando" para sempre).</summary>
    internal void ShowInstallState(InstallJob job)
    {
        State = job.State switch
        {
            JobState.Installed => "Instalada na pasta Amigos",
            JobState.Skipped => "Já estava na biblioteca",
            JobState.AwaitingDecision => "Aguardando sua decisão em Instalações",
            JobState.Failed or JobState.Quarantined or JobState.Unsupported or JobState.Cancelled => job.StateLabel,
            _ => "Recebida — " + job.StateLabel.ToLowerInvariant(),
        };
        if (job.State is JobState.Failed or JobState.Quarantined or JobState.Unsupported) Error = job.ErrorMessage;
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _owner.CancelTransfer(this);
}

public sealed partial class RoomViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Dictionary<string, CancellationTokenSource> _transferCts = new();
    private readonly Dictionary<string, TransferItem> _transferById = new();
    private bool _askedThisSession;

    public RoomViewModel(MainViewModel main)
    {
        _main = main;
        Room.PeersChanged += () => Ui.Post(LoadPeers);
        Room.ComparisonUpdated += c => Ui.Post(() => Apply(c));
        Room.TransferChanged += t => Ui.Post(() => OnTransfer(t));
        main.Services.Pipeline.JobChanged += job => Ui.Post(() => OnJobChanged(job));
        HasRoom = Room.HasRoom;
        UpdateServerStatus();
        LoadPeers();
    }

    private AppServices Services => _main.Services;
    private RoomService Room => _main.Services.Room;

    [ObservableProperty] private bool _hasRoom;
    [ObservableProperty] private string? _inviteCode;
    [ObservableProperty] private string _joinCode = "";
    [ObservableProperty] private string _serverStatus = "";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _summary;
    [ObservableProperty] private string? _comparedAt;
    [ObservableProperty] private int _onlineCount;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string _newPeerName = "";
    [ObservableProperty] private string _newPeerAddress = "";
    [ObservableProperty] private string _newPeerPort = "47831";

    [ObservableProperty] private ObservableCollection<PeerItem> _peers = [];
    [ObservableProperty] private ObservableCollection<ExclusiveItem> _exclusive = [];
    [ObservableProperty] private ObservableCollection<MissingItem> _missing = [];
    public ObservableCollection<TransferItem> Transfers { get; } = [];

    public int ExclusiveSelected => Exclusive.Count(e => e.IsSelected);
    public int MissingSelected => Missing.Count(m => m.IsSelected);
    public int PendingCount => Exclusive.Count(e => e.Status == PermissionStatus.NotEvaluated);

    public string StatusLine => !HasRoom ? "Sem sala" : OnlineCount == 1 ? "Sala: 1 online" : $"Sala: {OnlineCount} online";

    public string NetworkInfo
    {
        get
        {
            var address = Room.ResolveBindAddress();
            return address is null
                ? "Nenhuma VPN detectada. Conecte a Radmin VPN, Tailscale, ZeroTier ou Hamachi (ou escolha a rede em Configurações → Sala)."
                : $"Rede da sala: {address} · porta {Services.Settings.Current.SyncPort}";
        }
    }

    public bool DontAskAboutExclusives
    {
        get => Services.Settings.Current.DontAskAboutExclusives;
        set
        {
            Services.Settings.Update(s => s.DontAskAboutExclusives = value);
            OnPropertyChanged();
        }
    }

    partial void OnHasRoomChanged(bool value) => OnPropertyChanged(nameof(StatusLine));
    partial void OnOnlineCountChanged(int value) => OnPropertyChanged(nameof(StatusLine));

    private void UpdateServerStatus()
    {
        ServerStatus = Room.Server.IsRunning
            ? $"Recebendo amigos em {Room.Server.ListenUrl}"
            : HasRoom ? "Servidor da sala parado — clique em Atualizar para conectar." : "";
        OnPropertyChanged(nameof(NetworkInfo));
    }

    private void LoadPeers()
    {
        var counts = Room.LastComparison?.PeerCounts;
        Peers = new ObservableCollection<PeerItem>(Room.Peers.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).Select(p =>
        {
            string? countText = null;
            if (counts is not null && counts.TryGetValue(p.Id, out var c))
                countText = $"{c.Have:N0} músicas · {c.Shared:N0} disponíveis";
            return new PeerItem
            {
                Id = p.Id,
                Name = string.IsNullOrWhiteSpace(p.DisplayName) ? p.Address : p.DisplayName,
                Endpoint = $"{p.Address}:{p.Port}",
                IsOnline = p.Status == "online",
                StatusLabel = p.Status switch { "online" => "online", "offline" => "offline", _ => "ainda não verificado" },
                Counts = countText,
                LastSeen = p.LastSeenAt is { } seen ? "visto " + seen.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.CurrentCulture) : null,
            };
        }));
        OnlineCount = Peers.Count(p => p.IsOnline);
    }

    private void Apply(RoomComparison comparison)
    {
        Summary = comparison.Summary;
        ComparedAt = $"Última comparação: {comparison.ComparedAt.ToLocalTime():HH:mm}" + (comparison.Complete ? "" : " (parcial)");

        var exclusive = new ObservableCollection<ExclusiveItem>(comparison.Exclusive
            .OrderBy(e => e.Status == PermissionStatus.NotEvaluated ? 0 : 1)
            .Select(e => new ExclusiveItem(e)));
        foreach (var item in exclusive) item.PropertyChanged += OnExclusiveChanged;
        Exclusive = exclusive;

        var transferring = Transfers.Where(t => t.CanCancel).Select(t => t.ContentId).ToHashSet();
        var missing = new ObservableCollection<MissingItem>(comparison.Missing.Select(m => new MissingItem(m) { IsQueued = transferring.Contains(m.Item.ContentId) }));
        foreach (var item in missing) item.PropertyChanged += OnMissingChanged;
        Missing = missing;

        OnPropertyChanged(nameof(ExclusiveSelected));
        OnPropertyChanged(nameof(MissingSelected));
        OnPropertyChanged(nameof(PendingCount));
        LoadPeers();

        // Seção 15.6: avisar uma vez por sessão (a menos que o usuário tenha pedido para não perguntar).
        if (comparison.PendingDecisions > 0 && !DontAskAboutExclusives && !_askedThisSession)
        {
            _askedThisSession = true;
            _main.Notices.Show(
                $"Você tem {comparison.PendingDecisions} música(s) que ninguém mais na sala tem. Quer disponibilizá-las para os amigos?",
                NoticeKind.Info,
                ("Revisar", () => { SelectedTab = 0; _main.Section = Section.Room; }),
                ("Agora não", () => { }));
        }
    }

    private void OnExclusiveChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExclusiveItem.IsSelected)) OnPropertyChanged(nameof(ExclusiveSelected));
        if (e.PropertyName == nameof(ExclusiveItem.Status)) OnPropertyChanged(nameof(PendingCount));
    }

    private void OnMissingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MissingItem.IsSelected)) OnPropertyChanged(nameof(MissingSelected));
    }

    // ------------------------------------------------------------ sala

    [RelayCommand]
    private async Task CreateRoom()
    {
        Room.CreateRoom();
        Services.Settings.Update(s => s.SyncEnabled = true);
        HasRoom = true;
        CreateInvite();
        await ConnectAsync(quiet: false);
    }

    [RelayCommand]
    private void CreateInvite()
    {
        Error = null;
        try
        {
            InviteCode = Room.CreateInvite();
        }
        catch (SyncException ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private void CopyInvite()
    {
        if (string.IsNullOrEmpty(InviteCode)) CreateInvite();
        if (string.IsNullOrEmpty(InviteCode)) return;
        try
        {
            Clipboard.SetText(InviteCode);
            _main.Notices.Show("Convite copiado. Envie só para amigos de confiança: ele dá acesso às músicas que você compartilhar.",
                NoticeKind.Success);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _main.Notices.Show("A área de transferência está ocupada. Tente de novo.", NoticeKind.Warning);
        }
    }

    [RelayCommand]
    private async Task Join()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(JoinCode)) return;
        IsBusy = true;
        try
        {
            var code = JoinCode.Trim();
            var peer = await Task.Run(() => Room.JoinAsync(code));
            HasRoom = true;
            JoinCode = "";
            _main.Notices.Show($"Você entrou na sala de {peer.DisplayName}.", NoticeKind.Success);
        }
        catch (SyncException ex)
        {
            Error = ex.Message;
            IsBusy = false;
            return;
        }
        IsBusy = false;
        UpdateServerStatus();
        await RefreshCoreAsync(quiet: false);
    }

    [RelayCommand]
    private async Task Leave()
    {
        if (!Ui.Confirm("Sair da sala? Os amigos salvos serão esquecidos e você deixará de receber conexões. As permissões de compartilhamento continuam guardadas.",
                "Sair da sala"))
            return;
        foreach (var cts in _transferCts.Values) cts.Cancel();
        await Task.Run(() => Room.Server.StopAsync());
        Room.LeaveRoom();
        Services.Settings.Update(s => s.SyncEnabled = false);
        HasRoom = false;
        InviteCode = null;
        Summary = null;
        ComparedAt = null;
        Exclusive = [];
        Missing = [];
        LoadPeers();
        UpdateServerStatus();
    }

    /// <summary>Liga o servidor (se preciso) e compara as bibliotecas.</summary>
    public async Task ConnectAsync(bool quiet)
    {
        Error = null;
        try
        {
            await Task.Run(() => Room.EnsureServerAsync());
        }
        catch (SyncException ex)
        {
            if (quiet) _main.Notices.Show("Sala: " + ex.Message, NoticeKind.Warning);
            else Error = ex.Message;
        }
        UpdateServerStatus();
        await RefreshCoreAsync(quiet);
    }

    [RelayCommand]
    private Task Refresh() => ConnectAsync(quiet: false);

    /// <summary>Reinicia o servidor (depois de mudar porta ou rede).</summary>
    public async Task RestartServerAsync()
    {
        await Task.Run(() => Room.Server.StopAsync());
        if (HasRoom) await ConnectAsync(quiet: false);
        else UpdateServerStatus();
    }

    private async Task RefreshCoreAsync(bool quiet)
    {
        if (!Room.HasRoom) return;
        IsBusy = true;
        try
        {
            await Task.Run(() => Room.RefreshAsync());
        }
        catch (SyncException ex)
        {
            if (quiet) Serilog.Log.Warning(ex, "Falha ao comparar a sala");
            else Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void AddPeer()
    {
        Error = null;
        if (!int.TryParse(NewPeerPort, out var port) || port is < 1 or > 65535)
        {
            Error = "Porta inválida.";
            return;
        }
        try
        {
            Room.AddPeer(string.IsNullOrWhiteSpace(NewPeerName) ? NewPeerAddress.Trim() : NewPeerName.Trim(), NewPeerAddress.Trim(), port);
            NewPeerName = "";
            NewPeerAddress = "";
        }
        catch (SyncException ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private void RemovePeer(PeerItem? peer)
    {
        if (peer is null || !Ui.Confirm($"Remover {peer.Name} da sala?", "Remover participante")) return;
        Room.RemovePeer(peer.Id);
    }

    // ------------------------------------------------------------ exclusivas (consentimento)

    [RelayCommand]
    private void SelectAllExclusive()
    {
        foreach (var item in Exclusive) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearExclusive()
    {
        foreach (var item in Exclusive) item.IsSelected = false;
    }

    [RelayCommand]
    private void ShareSelected()
    {
        var selected = Exclusive.Where(e => e.IsSelected).ToList();
        if (selected.Count == 0) return;
        Services.Sharing.Authorize(selected.Select(e => e.ContentId));
        foreach (var item in selected)
        {
            item.Status = PermissionStatus.Authorized;
            item.IsSelected = false;
        }
        _main.Notices.Show($"{selected.Count} música(s) disponível(is) para a sala.", NoticeKind.Success);
    }

    [RelayCommand]
    private void DenySelected()
    {
        var selected = Exclusive.Where(e => e.IsSelected).ToList();
        if (selected.Count == 0) return;
        Services.Sharing.Deny(selected.Select(e => e.ContentId));
        foreach (var item in selected)
        {
            item.Status = item.Status == PermissionStatus.Authorized ? PermissionStatus.Revoked : PermissionStatus.Denied;
            item.IsSelected = false;
        }
    }

    // ------------------------------------------------------------ faltantes e transferências

    [RelayCommand]
    private void SelectAllMissing()
    {
        foreach (var item in Missing.Where(m => !m.IsQueued)) item.IsSelected = true;
    }

    [RelayCommand]
    private void ClearMissing()
    {
        foreach (var item in Missing) item.IsSelected = false;
    }

    [RelayCommand]
    private void DownloadSelected()
    {
        var selected = Missing.Where(m => m.IsSelected && !m.IsQueued).ToList();
        if (selected.Count == 0) return;
        foreach (var item in selected)
        {
            item.IsSelected = false;
            item.IsQueued = true;
            _ = DownloadAsync(item);
        }
        SelectedTab = 2;
    }

    private async Task DownloadAsync(MissingItem item)
    {
        var cts = new CancellationTokenSource();
        _transferCts[item.ContentId] = cts;
        try
        {
            var job = await Task.Run(() => Room.DownloadAsync(item.Source, null, cts.Token));
            if (job is null)
            {
                item.IsQueued = false;
                _main.Notices.Show($"Não foi possível baixar \"{item.Title}\" de nenhum amigo.", NoticeKind.Error,
                    ("Ver transferências", () => { SelectedTab = 2; _main.Section = Section.Room; }));
            }
        }
        catch (OperationCanceledException)
        {
            item.IsQueued = false;
        }
        catch (SyncException ex)
        {
            item.IsQueued = false;
            _main.Notices.Show($"\"{item.Title}\": {ex.Message}", NoticeKind.Error);
        }
        finally
        {
            _transferCts.Remove(item.ContentId);
            cts.Dispose();
        }
    }

    private void OnJobChanged(InstallJob job)
    {
        // Enquanto baixa, o estado vem da transferência; depois, da instalação.
        var item = Transfers.FirstOrDefault(t => t.JobId == job.Id);
        if (item is null || item.CanCancel) return;
        item.ShowInstallState(job);
    }

    private void OnTransfer(TransferInfo info)
    {
        if (!_transferById.TryGetValue(info.ContentId, out var item) || !item.CanCancel)
        {
            if (item is not null) Transfers.Remove(item);
            item = new TransferItem(this, info);
            _transferById[info.ContentId] = item;
            Transfers.Insert(0, item);
        }
        else
        {
            item.Update(info);
        }

        if (info.JobId is { } jobId)
        {
            if (item.CanCancel && _transferCts.TryGetValue(info.ContentId, out var cts))
                _main.Downloads.Register(jobId, () => cts.Cancel());
            else if (!item.CanCancel)
            {
                _main.Downloads.Unregister(jobId);
                // A instalação pode ter andado (ou terminado) antes deste aviso chegar.
                if (info.Error is null && Services.Pipeline.Get(jobId) is { State: not JobState.Downloading } job)
                    item.ShowInstallState(job);
            }
        }
    }

    internal void CancelTransfer(TransferItem item)
    {
        if (_transferCts.TryGetValue(item.ContentId, out var cts)) cts.Cancel();
    }

    [RelayCommand]
    private void OpenInStore(MissingItem? item)
    {
        if (item?.OriginUrl is not { } url) return;
        _main.Store.Navigate(url);
        _main.Section = Section.Store;
    }
}

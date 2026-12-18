using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Roadie.Core.Data;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;
using Roadie.Core.Settings;

namespace Roadie.Sync;

public sealed record NetworkAddress(IPAddress Address, string Adapter, bool LooksLikeVpn)
{
    public override string ToString() => $"{Address} — {Adapter}{(LooksLikeVpn ? " (VPN)" : "")}";
}

public static class NetworkHelper
{
    /// <summary>Endereços IPv4 ativos. Radmin VPN usa 26.0.0.0/8; Tailscale, 100.64.0.0/10.</summary>
    public static List<NetworkAddress> LocalAddresses()
    {
        var list = new List<NetworkAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                list.Add(new NetworkAddress(unicast.Address, nic.Name, IsVpn(unicast.Address, nic.Description + " " + nic.Name)));
            }
        }
        return list.OrderByDescending(a => a.LooksLikeVpn).ToList();
    }

    public static bool IsVpn(IPAddress address, string adapterText)
    {
        var b = address.GetAddressBytes();
        if (b[0] == 26) return true;                              // Radmin VPN
        if (b[0] == 100 && (b[1] & 0xC0) == 64) return true;      // Tailscale (CGNAT)
        return adapterText.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
            || adapterText.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
            || adapterText.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
            || adapterText.Contains("Hamachi", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Convite da sala: id, segredo e o endereço de quem convidou, num único código para colar.</summary>
public sealed record RoomInvite(int V, string Room, string Secret, string Host, int Port, string Name, string Id)
{
    public const string Prefix = "ROADIE-";

    public string Encode() =>
        Prefix + Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, SyncProtocol.Json)));

    public static RoomInvite? TryDecode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var text = code.Trim();
        if (!text.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var raw = text[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            raw = raw.PadRight(raw.Length + (4 - raw.Length % 4) % 4, '=');
            var invite = JsonSerializer.Deserialize<RoomInvite>(Convert.FromBase64String(raw), SyncProtocol.Json);
            if (invite is null || invite.V != 1 || string.IsNullOrWhiteSpace(invite.Room) || string.IsNullOrWhiteSpace(invite.Secret)
                || !IPAddress.TryParse(invite.Host, out _) || invite.Port is < 1 or > 65535)
                return null;
            return invite;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    internal static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class TransferInfo
{
    public required string ContentId { get; init; }
    public required string Title { get; init; }
    public required string PeerName { get; init; }
    public string? JobId { get; set; }
    public long Done { get; set; }
    public long Total { get; set; }
    public string State { get; set; } = "Na fila";
    public string? Error { get; set; }
    public double Progress => Total > 0 ? Math.Clamp(Done / (double)Total, 0, 1) : 0;
}

/// <summary>Sala: participantes, comparação de bibliotecas e transferências (seções 14–17).</summary>
public sealed class RoomService : IAsyncDisposable
{
    private readonly SettingsStore _settings;
    private readonly PeerStore _peers;
    private readonly SharingStore _sharing;
    private readonly InventoryBuilder _inventory;
    private readonly LibraryService _library;
    private readonly InstallPipeline _pipeline;
    private readonly PeerServer _server;
    private readonly PeerClient _client;
    private readonly SemaphoreSlim _transfers = new(2, 2);

    public RoomService(SettingsStore settings, PeerStore peers, SharingStore sharing, InventoryBuilder inventory,
        LibraryService library, InstallPipeline pipeline, PeerServer server, PeerClient client)
    {
        _settings = settings;
        _peers = peers;
        _sharing = sharing;
        _inventory = inventory;
        _library = library;
        _pipeline = pipeline;
        _server = server;
        _client = client;
        _server.PeerAnnounced += _ => PeersChanged?.Invoke();
    }

    public RoomComparison? LastComparison { get; private set; }
    public List<TransferInfo> Transfers { get; } = [];

    public event Action<RoomComparison>? ComparisonUpdated;
    public event Action<TransferInfo>? TransferChanged;
    public event Action? PeersChanged;

    public bool HasRoom => !string.IsNullOrEmpty(_settings.Current.RoomId) && !string.IsNullOrEmpty(_settings.Current.RoomSecret);

    public RoomCredentials? Credentials =>
        HasRoom ? new RoomCredentials(_settings.Current.RoomId!, _settings.Current.RoomSecret!) : null;

    public PeerServer Server => _server;

    public IReadOnlyList<PeerRecord> Peers => _peers.GetAll();

    // ------------------------------------------------------------ sala

    public void CreateRoom()
    {
        _settings.Update(s =>
        {
            s.RoomId = RoomInvite.Base64Url(RandomNumberGenerator.GetBytes(6));
            s.RoomSecret = RoomInvite.Base64Url(RandomNumberGenerator.GetBytes(32));
        });
    }

    public void LeaveRoom()
    {
        _settings.Update(s => { s.RoomId = null; s.RoomSecret = null; });
        foreach (var peer in _peers.GetAll()) _peers.Delete(peer.Id);
        LastComparison = null;
        PeersChanged?.Invoke();
    }

    public string CreateInvite()
    {
        if (!HasRoom) CreateRoom();
        var s = _settings.Current;
        var host = ResolveBindAddress() ?? throw new SyncException("Escolha a rede da sala (por exemplo, o IP da Radmin VPN) nas configurações.");
        return new RoomInvite(1, s.RoomId!, s.RoomSecret!, host.ToString(), s.SyncPort, s.Nickname, s.PeerId).Encode();
    }

    /// <summary>Entra na sala do convite, salva quem convidou e se apresenta a ele.</summary>
    public async Task<PeerRecord> JoinAsync(string inviteCode, CancellationToken ct = default)
    {
        var invite = RoomInvite.TryDecode(inviteCode) ?? throw new SyncException("Código de convite inválido.");
        if (invite.Id == _settings.Current.PeerId) throw new SyncException("Este convite foi criado por você mesmo.");
        _settings.Update(s => { s.RoomId = invite.Room; s.RoomSecret = invite.Secret; s.SyncEnabled = true; });
        var peer = new PeerRecord { Id = invite.Id, DisplayName = invite.Name, Address = invite.Host, Port = invite.Port, Status = "?" };
        _peers.Save(peer);
        PeersChanged?.Invoke();

        await EnsureServerAsync(ct);
        try
        {
            var s = _settings.Current;
            await _client.HelloAsync(peer, Credentials!, new HelloRequest(s.PeerId, s.Nickname, s.SyncPort), ct);
            peer.Status = "online";
            peer.LastSeenAt = DateTime.UtcNow;
            _peers.Save(peer);
        }
        catch (SyncException ex)
        {
            Serilog.Log.Warning(ex, "Não foi possível se apresentar a {Peer}", peer.DisplayName);
        }
        return peer;
    }

    public void AddPeer(string name, string address, int port)
    {
        if (!IPAddress.TryParse(address, out _)) throw new SyncException("Endereço IP inválido.");
        _peers.Save(new PeerRecord { Id = "manual-" + address + ":" + port, DisplayName = name, Address = address, Port = port, Status = "?" });
        PeersChanged?.Invoke();
    }

    public void RemovePeer(string id)
    {
        _peers.Delete(id);
        PeersChanged?.Invoke();
    }

    public IPAddress? ResolveBindAddress()
    {
        var configured = _settings.Current.SyncBindAddress;
        if (!string.IsNullOrWhiteSpace(configured) && IPAddress.TryParse(configured, out var ip)) return ip;
        return NetworkHelper.LocalAddresses().FirstOrDefault(a => a.LooksLikeVpn)?.Address;
    }

    public async Task EnsureServerAsync(CancellationToken ct = default)
    {
        if (_server.IsRunning || !HasRoom) return;
        var address = ResolveBindAddress() ?? throw new SyncException(
            "Nenhuma rede de VPN encontrada. Conecte a Radmin VPN (ou outra) ou escolha a rede nas configurações da Sala.");
        try
        {
            await _server.StartAsync(address, _settings.Current.SyncPort, ct);
        }
        catch (IOException ex)
        {
            throw new SyncException($"A porta {_settings.Current.SyncPort} está ocupada ou bloqueada: {ex.Message}", ex);
        }
    }

    // ------------------------------------------------------------ comparação

    public async Task<RoomComparison> RefreshAsync(CancellationToken ct = default)
    {
        var room = Credentials ?? throw new SyncException("Você ainda não está em uma sala.");
        var peers = _peers.GetAll();
        var tasks = peers.Select(async peer =>
        {
            try
            {
                var manifest = await _client.ManifestAsync(peer, room, ct);
                peer.Status = "online";
                peer.LastSeenAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(manifest.Peer.Name)) peer.DisplayName = manifest.Peer.Name;
                _peers.Save(peer);
                return new PeerInventory(peer, manifest, null);
            }
            catch (SyncException ex)
            {
                peer.Status = "offline";
                _peers.Save(peer);
                return new PeerInventory(peer, null, ex.Message);
            }
        });
        var inventories = await Task.WhenAll(tasks);

        var comparison = RoomComparer.Compare(_inventory.EligibleSongs(), _library.GetAll(), _sharing.GetAll(), inventories);
        LastComparison = comparison;
        ComparisonUpdated?.Invoke(comparison);
        PeersChanged?.Invoke();
        return comparison;
    }

    // ------------------------------------------------------------ transferências

    /// <summary>Baixa uma música de um amigo e a entrega ao pipeline (origem "Amigos", RF-SYN-029).</summary>
    public async Task<InstallJob?> DownloadAsync(MissingSong missing, PeerRecord? preferred = null, CancellationToken ct = default)
    {
        var room = Credentials ?? throw new SyncException("Você ainda não está em uma sala.");
        var candidates = preferred is not null ? [preferred] : missing.OfferedBy.ToList();
        var transfer = new TransferInfo
        {
            ContentId = missing.Item.ContentId,
            Title = missing.Item.DisplayTitle,
            PeerName = candidates.FirstOrDefault()?.DisplayName ?? "?",
            Total = missing.Item.TotalBytes,
        };
        lock (Transfers) Transfers.Insert(0, transfer);
        TransferChanged?.Invoke(transfer);

        await _transfers.WaitAsync(ct);
        try
        {
            foreach (var peer in candidates)
            {
                transfer.State = "Baixando";
                TransferChanged?.Invoke(transfer);
                InstallJob? job = null;
                try
                {
                    var manifest = await _client.SongAsync(peer, room, missing.Item.ContentId, ct);
                    PeerClient.Validate(manifest, missing.Item.ContentId);
                    job = _pipeline.BeginDownload(JobSource.Peer, manifest.Name, peerName: peer.DisplayName,
                        peerContentId: manifest.ContentId, totalBytes: manifest.Files.Sum(f => f.Size));
                    transfer.JobId = job.Id;
                    var progress = new Progress<(long Done, long Total)>(p =>
                    {
                        transfer.Done = p.Done;
                        transfer.Total = p.Total;
                        _pipeline.ReportDownloadProgress(job.Id, p.Done, p.Total);
                        TransferChanged?.Invoke(transfer);
                    });
                    await _client.DownloadSongAsync(peer, room, manifest, missing.Item.ContentId, job.DownloadPath, progress, ct);
                    _pipeline.CompleteDownload(job.Id);
                    transfer.State = "Recebida — instalando";
                    TransferChanged?.Invoke(transfer);
                    return job;
                }
                catch (SyncException ex)
                {
                    if (job is not null) _pipeline.FailDownload(job.Id, ex.Message);
                    transfer.Error = ex.Message;
                    Serilog.Log.Warning(ex, "Falha ao baixar {Id} de {Peer}", missing.Item.ContentId, peer.DisplayName);
                }
                catch (OperationCanceledException)
                {
                    if (job is not null) _pipeline.FailDownload(job.Id, null, cancelled: true);
                    transfer.State = "Cancelada";
                    TransferChanged?.Invoke(transfer);
                    throw;
                }
            }
            transfer.State = "Falhou";
            TransferChanged?.Invoke(transfer);
            return null;
        }
        finally
        {
            _transfers.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _transfers.Dispose();
    }
}

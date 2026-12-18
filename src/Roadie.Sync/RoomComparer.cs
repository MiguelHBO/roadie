using Roadie.Core.Data;
using Roadie.Core.Library;

namespace Roadie.Sync;

public sealed record PeerInventory(PeerRecord Peer, InventoryManifest? Manifest, string? Error)
{
    public bool Online => Manifest is not null;
}

/// <summary>Música que só eu tenho entre os participantes conectados.</summary>
public sealed record ExclusiveSong(SongRecord Song, PermissionStatus Status, IReadOnlyList<string> ProbableMatchPeers);

/// <summary>Música que algum amigo disponibiliza e eu não tenho.</summary>
public sealed record MissingSong(InventoryItem Item, IReadOnlyList<PeerRecord> OfferedBy, SongRecord? LocalProbableMatch);

public sealed class RoomComparison
{
    public List<PeerRecord> Online { get; } = [];
    public List<(PeerRecord Peer, string Error)> Offline { get; } = [];
    public List<ExclusiveSong> Exclusive { get; } = [];
    public List<MissingSong> Missing { get; } = [];
    /// <summary>Por id de participante: (músicas que ele tem, músicas que ele disponibiliza).</summary>
    public Dictionary<string, (int Have, int Shared)> PeerCounts { get; } = [];
    public int SharedWithSomeone { get; set; }
    public DateTime ComparedAt { get; } = DateTime.UtcNow;

    /// <summary>A comparação só vale para quem respondeu (seção 15.2): com alguém offline, ela é parcial.</summary>
    public bool Complete => Offline.Count == 0;

    public int PendingDecisions => Exclusive.Count(e => e.Status == PermissionStatus.NotEvaluated);

    public string Summary =>
        Online.Count == 0
            ? "Nenhum participante online."
            : $"{Exclusive.Count} músicas exclusivas entre os participantes conectados — {PendingDecisions} aguardam sua decisão."
              + (Complete ? "" : $" Comparação parcial: {Offline.Count} participante(s) offline.");
}

public static class RoomComparer
{
    /// <param name="eligible">Minhas músicas que participam do Sync.</param>
    /// <param name="allLocal">Todas as minhas músicas (uma música fora do Sync não conta como "faltando").</param>
    public static RoomComparison Compare(
        IReadOnlyList<SongRecord> eligible,
        IReadOnlyList<SongRecord> allLocal,
        IReadOnlyDictionary<string, PermissionStatus> permissions,
        IEnumerable<PeerInventory> inventories)
    {
        var result = new RoomComparison();
        var online = new List<(PeerRecord Peer, InventoryManifest Manifest)>();
        foreach (var inv in inventories)
        {
            if (inv.Manifest is { } m)
            {
                online.Add((inv.Peer, m));
                result.Online.Add(inv.Peer);
                result.PeerCounts[inv.Peer.Id] = (m.Have.Union(m.Items.Select(i => i.ContentId)).Count(), m.Items.Count);
            }
            else result.Offline.Add((inv.Peer, inv.Error ?? "Sem resposta"));
        }
        if (online.Count == 0) return result;

        var remoteHave = new HashSet<string>(online.SelectMany(o => o.Manifest.Have.Concat(o.Manifest.Items.Select(i => i.ContentId))));
        var remoteByKey = online
            .SelectMany(o => o.Manifest.Items.Where(i => i.LogicalKey is not null).Select(i => (i.LogicalKey!, o.Peer.DisplayName)))
            .GroupBy(x => x.Item1)
            .ToDictionary(g => g.Key, g => g.Select(x => x.DisplayName).Distinct().ToList());

        foreach (var song in eligible.GroupBy(s => s.ContentId).Select(g => g.First()))
        {
            if (remoteHave.Contains(song.ContentId))
            {
                result.SharedWithSomeone++;
                continue;
            }
            var matches = song.LogicalKey is not null && remoteByKey.TryGetValue(song.LogicalKey, out var peers) ? peers : [];
            result.Exclusive.Add(new ExclusiveSong(song, permissions.GetValueOrDefault(song.ContentId), matches));
        }

        var localIds = new HashSet<string>(allLocal.Select(s => s.ContentId));
        var localByKey = allLocal.Where(s => s.LogicalKey is not null)
            .GroupBy(s => s.LogicalKey!).ToDictionary(g => g.Key, g => g.First());

        foreach (var group in online
                     .SelectMany(o => o.Manifest.Items.Select(i => (o.Peer, Item: i)))
                     .Where(x => !localIds.Contains(x.Item.ContentId))
                     .GroupBy(x => x.Item.ContentId))
        {
            var item = group.First().Item;
            var match = item.LogicalKey is not null ? localByKey.GetValueOrDefault(item.LogicalKey) : null;
            result.Missing.Add(new MissingSong(item, group.Select(x => x.Peer).DistinctBy(p => p.Id).ToList(), match));
        }

        result.Exclusive.Sort((a, b) => string.Compare(a.Song.Artist + a.Song.Title, b.Song.Artist + b.Song.Title, StringComparison.CurrentCultureIgnoreCase));
        result.Missing.Sort((a, b) => string.Compare(a.Item.Artist + a.Item.Title, b.Item.Artist + b.Item.Title, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }
}

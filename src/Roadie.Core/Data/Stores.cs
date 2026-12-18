using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;

namespace Roadie.Core.Data;

internal static class Iso
{
    public static string Now() => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    public static string Of(DateTime value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    public static DateTime Parse(string value) => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}

public sealed class JobStore
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly Database _db;

    public JobStore(Database db) => _db = db;

    public void Save(InstallJob job)
    {
        job.UpdatedAt = DateTime.UtcNow;
        _db.Execute("""
            INSERT INTO install_jobs(id, state, created_at, updated_at, data) VALUES($id, $s, $c, $u, $d)
            ON CONFLICT(id) DO UPDATE SET state = excluded.state, updated_at = excluded.updated_at, data = excluded.data
            """,
            ("$id", job.Id), ("$s", job.State.ToString()), ("$c", Iso.Of(job.CreatedAt)), ("$u", Iso.Of(job.UpdatedAt)),
            ("$d", JsonSerializer.Serialize(job, Json)));
    }

    public List<InstallJob> LoadRecent(int limit = 500) =>
        _db.Query("SELECT data FROM install_jobs ORDER BY created_at DESC LIMIT $l",
            r => JsonSerializer.Deserialize<InstallJob>(r.GetString(0), Json)!, ("$l", limit));

    public InstallJob? Load(string id) =>
        _db.Query("SELECT data FROM install_jobs WHERE id = $id",
            r => JsonSerializer.Deserialize<InstallJob>(r.GetString(0), Json)!, ("$id", id)).FirstOrDefault();

    public void Delete(string id)
    {
        _db.Execute("DELETE FROM install_jobs WHERE id = $id", ("$id", id));
        _db.Execute("DELETE FROM job_events WHERE job_id = $id", ("$id", id));
    }

    public void AddEvent(string jobId, string level, string message) =>
        _db.Execute("INSERT INTO job_events(job_id, at, level, message) VALUES($j, $a, $l, $m)",
            ("$j", jobId), ("$a", Iso.Now()), ("$l", level), ("$m", message));

    public List<(DateTime At, string Level, string Message)> Events(string jobId) =>
        _db.Query("SELECT at, level, message FROM job_events WHERE job_id = $j ORDER BY id",
            r => (Iso.Parse(r.GetString(0)), r.GetString(1), r.GetString(2)), ("$j", jobId));
}

public sealed class HashCacheStore : IHashCache
{
    private readonly Database _db;

    public HashCacheStore(Database db) => _db = db;

    public bool TryGet(string path, long size, long modifiedTicks, out string hash)
    {
        hash = _db.Scalar<string>(
            "SELECT hash FROM hash_cache WHERE path = $p AND size = $s AND modified_ticks = $m",
            ("$p", path), ("$s", size), ("$m", modifiedTicks)) ?? string.Empty;
        return hash.Length > 0;
    }

    public void Set(string path, long size, long modifiedTicks, string hash) =>
        _db.Execute("""
            INSERT INTO hash_cache(path, size, modified_ticks, hash) VALUES($p, $s, $m, $h)
            ON CONFLICT(path) DO UPDATE SET size = excluded.size, modified_ticks = excluded.modified_ticks, hash = excluded.hash
            """, ("$p", path), ("$s", size), ("$m", modifiedTicks), ("$h", hash));

    public void Clear() => _db.Execute("DELETE FROM hash_cache");
}

public sealed class PeerRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string DisplayName { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public int Port { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public string? Status { get; set; }
}

public sealed class PeerStore
{
    private readonly Database _db;

    public PeerStore(Database db) => _db = db;

    public List<PeerRecord> GetAll() => _db.Query(
        "SELECT id, display_name, address, port, last_seen_at, status FROM peers ORDER BY display_name COLLATE NOCASE",
        r => new PeerRecord
        {
            Id = r.GetString(0),
            DisplayName = r.GetString(1),
            Address = r.GetString(2),
            Port = r.GetInt32(3),
            LastSeenAt = r.IsDBNull(4) ? null : Iso.Parse(r.GetString(4)),
            Status = r.IsDBNull(5) ? null : r.GetString(5),
        });

    public void Save(PeerRecord peer) => _db.Execute("""
        INSERT INTO peers(id, display_name, address, port, last_seen_at, status) VALUES($id, $n, $a, $p, $l, $s)
        ON CONFLICT(id) DO UPDATE SET display_name = excluded.display_name, address = excluded.address,
            port = excluded.port, last_seen_at = excluded.last_seen_at, status = excluded.status
        """,
        ("$id", peer.Id), ("$n", peer.DisplayName), ("$a", peer.Address), ("$p", peer.Port),
        ("$l", peer.LastSeenAt is null ? null : Iso.Of(peer.LastSeenAt.Value)), ("$s", peer.Status));

    public void Delete(string id) => _db.Execute("DELETE FROM peers WHERE id = $id", ("$id", id));
}

public sealed class OriginalsStore
{
    private readonly Database _db;

    public OriginalsStore(Database db) => _db = db;

    public void Add(string jobId, string path, long size, DateTime? keepUntil) =>
        _db.Execute("INSERT INTO originals(job_id, path, size, keep_until) VALUES($j, $p, $s, $k)",
            ("$j", jobId), ("$p", path), ("$s", size), ("$k", keepUntil is null ? null : Iso.Of(keepUntil.Value)));

    public List<(long Id, string Path)> Expired(DateTime now) =>
        _db.Query("SELECT id, path FROM originals WHERE keep_until IS NOT NULL AND keep_until < $n",
            r => (r.GetInt64(0), r.GetString(1)), ("$n", Iso.Of(now)));

    public string? FindForJob(string jobId) =>
        _db.Scalar<string>("SELECT path FROM originals WHERE job_id = $j ORDER BY id DESC LIMIT 1", ("$j", jobId));

    public long TotalBytes() => _db.Scalar<long>("SELECT COALESCE(SUM(size), 0) FROM originals");

    public void Remove(long id) => _db.Execute("DELETE FROM originals WHERE id = $id", ("$id", id));
}

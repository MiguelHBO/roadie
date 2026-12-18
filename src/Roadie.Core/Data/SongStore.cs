using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Roadie.Core.Library;

namespace Roadie.Core.Data;

public sealed class SongStore
{
    private readonly Database _db;

    public SongStore(Database db) => _db = db;

    private const string Columns =
        "id, content_id, path, root, kind, title, artist, album, charter, genre, year, length_ms, song_count, " +
        "pack_songs, instruments, logical_key, cover_path, origin, origin_url, origin_peer, job_id, yarg_status, " +
        "total_bytes, installed_at, last_scanned_at, is_valid, problem";

    public SongRecord Upsert(SongRecord song, IReadOnlyList<SongFileEntry>? files = null)
    {
        _db.InTransaction((connection, tx) =>
        {
            using (var cmd = Database.Command(connection, """
                INSERT INTO songs (content_id, path, root, kind, title, artist, album, charter, genre, year, length_ms,
                    song_count, pack_songs, instruments, logical_key, cover_path, origin, origin_url, origin_peer, job_id,
                    yarg_status, total_bytes, installed_at, last_scanned_at, is_valid, problem)
                VALUES ($content_id, $path, $root, $kind, $title, $artist, $album, $charter, $genre, $year, $length_ms,
                    $song_count, $pack_songs, $instruments, $logical_key, $cover_path, $origin, $origin_url, $origin_peer,
                    $job_id, $yarg_status, $total_bytes, $installed_at, $last_scanned_at, $is_valid, $problem)
                ON CONFLICT(path) DO UPDATE SET
                    content_id = excluded.content_id, root = excluded.root, kind = excluded.kind, title = excluded.title,
                    artist = excluded.artist, album = excluded.album, charter = excluded.charter, genre = excluded.genre,
                    year = excluded.year, length_ms = excluded.length_ms, song_count = excluded.song_count,
                    pack_songs = excluded.pack_songs, instruments = excluded.instruments, logical_key = excluded.logical_key,
                    cover_path = excluded.cover_path, origin = excluded.origin, origin_url = excluded.origin_url,
                    origin_peer = excluded.origin_peer, job_id = excluded.job_id, yarg_status = excluded.yarg_status,
                    total_bytes = excluded.total_bytes, installed_at = excluded.installed_at,
                    last_scanned_at = excluded.last_scanned_at, is_valid = excluded.is_valid, problem = excluded.problem
                RETURNING id;
                """,
                ("$content_id", song.ContentId), ("$path", song.Path), ("$root", song.Root), ("$kind", song.Kind.ToString()),
                ("$title", song.Title), ("$artist", song.Artist), ("$album", song.Album), ("$charter", song.Charter),
                ("$genre", song.Genre), ("$year", song.Year), ("$length_ms", song.LengthMs), ("$song_count", song.SongCount),
                ("$pack_songs", song.PackSongs.Count > 1 ? JsonSerializer.Serialize(song.PackSongs) : null),
                ("$instruments", song.Instruments), ("$logical_key", song.LogicalKey), ("$cover_path", song.CoverPath),
                ("$origin", song.Origin.ToString()), ("$origin_url", song.OriginUrl), ("$origin_peer", song.OriginPeer),
                ("$job_id", song.JobId), ("$yarg_status", song.YargStatus), ("$total_bytes", song.TotalBytes),
                ("$installed_at", Iso(song.InstalledAt)), ("$last_scanned_at", Iso(song.LastScannedAt)),
                ("$is_valid", song.IsValid ? 1 : 0), ("$problem", song.Problem)))
            {
                cmd.Transaction = tx;
                song.Id = (long)cmd.ExecuteScalar()!;
            }

            if (files is not null)
            {
                using (var delete = Database.Command(connection, "DELETE FROM song_files WHERE song_id = $id", ("$id", song.Id)))
                {
                    delete.Transaction = tx;
                    delete.ExecuteNonQuery();
                }
                foreach (var file in files)
                {
                    using var insert = Database.Command(connection,
                        "INSERT INTO song_files(song_id, relative_path, size, modified_ticks, hash) VALUES($id, $p, $s, $m, $h)",
                        ("$id", song.Id), ("$p", file.RelativePath), ("$s", file.Size), ("$m", file.ModifiedTicks), ("$h", file.Hash));
                    insert.Transaction = tx;
                    insert.ExecuteNonQuery();
                }
            }
        });
        return song;
    }

    public List<SongRecord> GetAll() =>
        _db.Query($"SELECT {Columns} FROM songs ORDER BY artist COLLATE NOCASE, title COLLATE NOCASE", Map);

    public SongRecord? GetById(long id) =>
        _db.Query($"SELECT {Columns} FROM songs WHERE id = $id", Map, ("$id", id)).FirstOrDefault();

    public SongRecord? GetByPath(string path) =>
        _db.Query($"SELECT {Columns} FROM songs WHERE path = $p", Map, ("$p", path)).FirstOrDefault();

    public List<SongRecord> FindByContentId(string contentId) =>
        _db.Query($"SELECT {Columns} FROM songs WHERE content_id = $c", Map, ("$c", contentId));

    public List<SongRecord> FindByLogicalKey(string logicalKey) =>
        _db.Query($"SELECT {Columns} FROM songs WHERE logical_key = $k", Map, ("$k", logicalKey));

    public List<SongFileEntry> GetFiles(long songId) =>
        _db.Query("SELECT relative_path, size, modified_ticks, hash FROM song_files WHERE song_id = $id ORDER BY relative_path",
            r => new SongFileEntry(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetString(3)), ("$id", songId));

    public void Delete(long id) => _db.Execute("DELETE FROM songs WHERE id = $id", ("$id", id));

    public void SetYargStatus(long id, string status) =>
        _db.Execute("UPDATE songs SET yarg_status = $s WHERE id = $id", ("$s", status), ("$id", id));

    public int CountInstalledSince(DateTime since) =>
        _db.Scalar<int>("SELECT COUNT(*) FROM songs WHERE installed_at > $t", ("$t", Iso(since)));

    private static string? Iso(DateTime? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTime? ParseIso(SqliteDataReader r, int i) =>
        r.IsDBNull(i) ? null : DateTime.Parse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static SongRecord Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        ContentId = r.GetString(1),
        Path = r.GetString(2),
        Root = Str(r, 3),
        Kind = Enum.Parse<SongKind>(r.GetString(4)),
        Title = Str(r, 5),
        Artist = Str(r, 6),
        Album = Str(r, 7),
        Charter = Str(r, 8),
        Genre = Str(r, 9),
        Year = r.IsDBNull(10) ? null : r.GetInt32(10),
        LengthMs = r.IsDBNull(11) ? null : r.GetInt64(11),
        SongCount = r.GetInt32(12),
        PackSongs = r.IsDBNull(13) ? new() : JsonSerializer.Deserialize<List<PackSong>>(r.GetString(13)) ?? new(),
        Instruments = Str(r, 14),
        LogicalKey = Str(r, 15),
        CoverPath = Str(r, 16),
        Origin = Enum.Parse<SongOrigin>(r.GetString(17)),
        OriginUrl = Str(r, 18),
        OriginPeer = Str(r, 19),
        JobId = Str(r, 20),
        YargStatus = r.GetString(21),
        TotalBytes = r.GetInt64(22),
        InstalledAt = ParseIso(r, 23),
        LastScannedAt = ParseIso(r, 24) ?? DateTime.UtcNow,
        IsValid = r.GetInt32(25) != 0,
        Problem = Str(r, 26),
    };
}

using Roadie.Core.Data;
using Roadie.Core.Library;
using Roadie.Core.Settings;

namespace Roadie.Sync;

/// <summary>Estados da permissão de cada música (seção 15.5).</summary>
public enum PermissionStatus { NotEvaluated, Authorized, Denied, Revoked }

/// <summary>
/// Permissões por música, ligadas ao content_id: se o conteúdo muda, o id muda e a nova versão volta a "Não avaliada".
/// </summary>
public sealed class SharingStore
{
    public const string RoomScope = "room";
    private readonly Database _db;

    public SharingStore(Database db) => _db = db;

    public event Action? Changed;

    public PermissionStatus Get(string contentId) =>
        Parse(_db.Scalar<string>("SELECT status FROM sharing_permissions WHERE content_id = $id AND scope = $scope",
            ("$id", contentId), ("$scope", RoomScope)));

    public Dictionary<string, PermissionStatus> GetAll() =>
        _db.Query("SELECT content_id, status FROM sharing_permissions WHERE scope = $scope",
                r => (Id: r.GetString(0), Status: Parse(r.GetString(1))), ("$scope", RoomScope))
            .ToDictionary(x => x.Id, x => x.Status);

    /// <summary>Autoriza as músicas marcadas. As demais não mudam (RF-SYN-008: só as selecionadas).</summary>
    public void Authorize(IEnumerable<string> contentIds) => SetMany(contentIds, _ => PermissionStatus.Authorized);

    /// <summary>Nega; uma música que estava autorizada passa a "Revogada" (RF-SYN-012).</summary>
    public void Deny(IEnumerable<string> contentIds) =>
        SetMany(contentIds, current => current is PermissionStatus.Authorized or PermissionStatus.Revoked
            ? PermissionStatus.Revoked
            : PermissionStatus.Denied);

    public void Revoke(IEnumerable<string> contentIds) => Deny(contentIds);

    private void SetMany(IEnumerable<string> contentIds, Func<PermissionStatus, PermissionStatus> next)
    {
        var ids = contentIds.Distinct().ToList();
        if (ids.Count == 0) return;
        var current = GetAll();
        _db.InTransaction((connection, transaction) =>
        {
            foreach (var id in ids)
            {
                var status = next(current.GetValueOrDefault(id, PermissionStatus.NotEvaluated));
                using var cmd = Database.Command(connection,
                    """
                    INSERT INTO sharing_permissions (content_id, scope, status, updated_at)
                    VALUES ($id, $scope, $status, $now)
                    ON CONFLICT(content_id, scope) DO UPDATE SET status = excluded.status, updated_at = excluded.updated_at
                    """,
                    ("$id", id), ("$scope", RoomScope), ("$status", status.ToString()), ("$now", DateTime.UtcNow.ToString("O")));
                cmd.Transaction = transaction;
                cmd.ExecuteNonQuery();
            }
        });
        Changed?.Invoke();
    }

    private static PermissionStatus Parse(string? value) =>
        Enum.TryParse<PermissionStatus>(value, out var status) ? status : PermissionStatus.NotEvaluated;
}

/// <summary>Monta o inventário local a partir da biblioteca e das permissões (seções 16 e 17.1).</summary>
public sealed class InventoryBuilder
{
    private readonly LibraryService _library;
    private readonly SharingStore _sharing;
    private readonly SettingsStore _settings;

    public InventoryBuilder(LibraryService library, SharingStore sharing, SettingsStore settings)
    {
        _library = library;
        _sharing = sharing;
        _settings = settings;
    }

    /// <summary>Músicas que participam do Sync: biblioteca gerenciada e, se configurado, as pastas externas (RF-SYN-001).</summary>
    public List<SongRecord> EligibleSongs()
    {
        var settings = _settings.Current;
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.LibraryRoot)) roots.Add(settings.LibraryRoot);
        if (settings.IncludeExternalRootsInSync) roots.AddRange(settings.ExternalRoots);
        return _library.GetAll()
            .Where(s => s.IsValid && roots.Any(r => LibraryService.IsUnder(s.Path, r)))
            .Where(s => File.Exists(s.Path) || Directory.Exists(s.Path))
            .ToList();
    }

    public InventoryManifest BuildManifest(PeerIdentity identity)
    {
        var settings = _settings.Current;
        var permissions = _sharing.GetAll();
        var songs = EligibleSongs();
        var items = songs
            .Where(s => permissions.GetValueOrDefault(s.ContentId) == PermissionStatus.Authorized)
            .GroupBy(s => s.ContentId)
            .Select(g => ToItem(g.First(), settings.AnnounceOriginUrl))
            .ToList();
        return new InventoryManifest
        {
            Peer = identity,
            Items = items,
            Have = _library.GetAll().Select(s => s.ContentId).Distinct().ToList(),
        };
    }

    public static InventoryItem ToItem(SongRecord song, bool announceOrigin) => new()
    {
        ContentId = song.ContentId,
        Kind = SyncProtocol.KindName(song.Kind),
        Title = song.Title,
        Artist = song.Artist,
        Album = song.Album,
        Charter = song.Charter,
        LogicalKey = song.LogicalKey,
        TotalBytes = song.TotalBytes,
        SongCount = song.SongCount,
        Songs = song.SongCount > 1 ? song.PackSongs.Select(p => new InventorySong(p.Title, p.Artist, p.Charter)).ToList() : null,
        OriginUrl = announceOrigin && song.Origin == SongOrigin.RhythmVerse ? song.OriginUrl : null,
    };

    /// <summary>A música autorizada e ainda presente com este content_id, ou null.</summary>
    public SongRecord? FindShared(string contentId)
    {
        if (_sharing.Get(contentId) != PermissionStatus.Authorized) return null;
        return EligibleSongs().FirstOrDefault(s => s.ContentId == contentId);
    }

    public SongManifest? BuildSongManifest(string contentId)
    {
        var song = FindShared(contentId);
        if (song is null) return null;
        var files = _library.GetFiles(song.Id)
            .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select((f, i) => new ManifestFile(i.ToString(), f.RelativePath.Replace('\\', '/'), f.Size, f.Hash))
            .ToList();
        return new SongManifest
        {
            ContentId = song.ContentId,
            Kind = SyncProtocol.KindName(song.Kind),
            Name = UnitName(song),
            Title = song.Title,
            Artist = song.Artist,
            Files = files,
        };
    }

    /// <summary>
    /// Caminho de um arquivo de uma música autorizada. Nunca aceita caminho vindo do peer:
    /// o arquivo é escolhido pelo índice no manifesto e conferido contra a biblioteca.
    /// </summary>
    public (string Path, long Size)? ResolveFile(string contentId, string fileId)
    {
        var song = FindShared(contentId);
        if (song is null || !int.TryParse(fileId, out var index) || index < 0) return null;
        var files = _library.GetFiles(song.Id).OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        if (index >= files.Count) return null;
        var entry = files[index];

        string full;
        if (song.Kind is SongKind.Con or SongKind.Sng)
        {
            full = song.Path; // a unidade é o próprio arquivo
        }
        else
        {
            var root = Path.GetFullPath(song.Path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            full = Path.GetFullPath(Path.Combine(root, entry.RelativePath));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        }

        var info = new FileInfo(full);
        if (!info.Exists || info.Length != entry.Size || info.LinkTarget is not null) return null;
        return (full, entry.Size);
    }

    public static string UnitName(SongRecord song)
    {
        var path = song.Path.TrimEnd(Path.DirectorySeparatorChar);
        if (song.Kind == SongKind.ExCon) path = Path.GetDirectoryName(path) ?? path;
        return Path.GetFileName(path);
    }
}

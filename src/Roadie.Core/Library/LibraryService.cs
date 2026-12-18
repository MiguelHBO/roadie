using Roadie.Core.Data;
using Roadie.Core.Formats;

namespace Roadie.Core.Library;

public interface ITrash
{
    /// <summary>Envia um arquivo ou pasta para a Lixeira (recuperável).</summary>
    void Delete(string path);
}

public sealed class RecycleBinTrash : ITrash
{
    public void Delete(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
            return;
        }
        const Microsoft.VisualBasic.FileIO.UIOption ui = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
        const Microsoft.VisualBasic.FileIO.RecycleOption recycle = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
        if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, ui, recycle);
        else if (File.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, ui, recycle);
    }
}

public sealed record ScanReport(int Found, int Indexed, int Removed, int Invalid);

/// <summary>Biblioteca: indexa unidades, mantém o SQLite em dia e responde a buscas por conteúdo.</summary>
public sealed class LibraryService
{
    private readonly SongStore _store;
    private readonly ContentHasher _hasher;
    private readonly AppPaths _paths;

    public LibraryService(SongStore store, ContentHasher hasher, AppPaths paths)
    {
        _store = store;
        _hasher = hasher;
        _paths = paths;
    }

    public event Action? Changed;

    public ContentHasher Hasher => _hasher;

    public SongRecord IndexUnit(
        SongUnit unit,
        SongOrigin origin = SongOrigin.Existing,
        string? root = null,
        string? originUrl = null,
        string? originPeer = null,
        string? jobId = null,
        DateTime? installedAt = null,
        CancellationToken ct = default)
    {
        var path = Path.GetFullPath(unit.Path);
        var existing = _store.GetByPath(path);
        var hashed = _hasher.HashUnit(path, unit.Kind, ct);
        var meta = SongMetadataReader.Read(unit);

        var record = new SongRecord
        {
            Id = existing?.Id ?? 0,
            ContentId = hashed.ContentId,
            Path = path,
            Root = root ?? existing?.Root,
            Kind = unit.Kind,
            Title = meta.Title,
            Artist = meta.Artist,
            Album = meta.Album,
            Charter = meta.Charter,
            Genre = meta.Genre,
            Year = meta.Year,
            LengthMs = meta.LengthMs,
            SongCount = Math.Max(1, meta.Songs.Count),
            PackSongs = meta.Songs.ToList(),
            Instruments = meta.Instruments,
            LogicalKey = LogicalKey.From(meta.Artist, meta.Title, meta.Charter),
            CoverPath = CoverFinder.Resolve(unit, hashed.ContentId, _paths.CoverCache),
            // Uma nova varredura não apaga a origem registrada na instalação.
            Origin = origin == SongOrigin.Existing && existing is not null ? existing.Origin : origin,
            OriginUrl = originUrl ?? existing?.OriginUrl,
            OriginPeer = originPeer ?? existing?.OriginPeer,
            JobId = jobId ?? existing?.JobId,
            YargStatus = existing?.ContentId == hashed.ContentId ? existing.YargStatus : "unknown",
            TotalBytes = hashed.TotalBytes,
            InstalledAt = installedAt ?? existing?.InstalledAt,
            LastScannedAt = DateTime.UtcNow,
            IsValid = meta.IsValid,
            Problem = meta.Problem,
        };
        _store.Upsert(record, hashed.Files);
        Changed?.Invoke();
        return record;
    }

    public ScanReport Scan(IEnumerable<string> roots, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        int found = 0, indexed = 0, invalid = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rootList = roots.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var root in rootList)
        {
            foreach (var unit in SongUnitFinder.Find(root, ct))
            {
                found++;
                seen.Add(Path.GetFullPath(unit.Path));
                progress?.Report(unit.Path);
                try
                {
                    var record = IndexUnit(unit, root: root, ct: ct);
                    indexed++;
                    if (!record.IsValid) invalid++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Falha ao indexar {Path}", unit.Path);
                }
            }
        }

        int removed = 0;
        foreach (var song in _store.GetAll())
        {
            bool underScannedRoot = rootList.Any(r => IsUnder(song.Path, r));
            bool missing = !File.Exists(song.Path) && !Directory.Exists(song.Path);
            if (missing || (underScannedRoot && !seen.Contains(song.Path)))
            {
                _store.Delete(song.Id);
                removed++;
            }
        }
        Changed?.Invoke();
        return new ScanReport(found, indexed, removed, invalid);
    }

    public IReadOnlyList<SongRecord> GetAll() => _store.GetAll();

    public SongRecord? GetById(long id) => _store.GetById(id);

    public IReadOnlyList<SongRecord> FindByContentId(string contentId) => _store.FindByContentId(contentId);

    public IReadOnlyList<SongRecord> FindByLogicalKey(string? logicalKey) =>
        logicalKey is null ? [] : _store.FindByLogicalKey(logicalKey);

    public IReadOnlyList<SongFileEntry> GetFiles(long songId) => _store.GetFiles(songId);

    public void Remove(SongRecord song, ITrash trash)
    {
        // ex-CON instalado pelo Roadie fica em "<pacote>\songs": a pasta do pacote vai junto para a Lixeira.
        var target = song.Path;
        if (song.Kind == SongKind.ExCon && Path.GetDirectoryName(target.TrimEnd(Path.DirectorySeparatorChar)) is { } container
            && song.Root is not null && IsUnder(container, song.Root)
            && Directory.GetFileSystemEntries(container).Length == 1)
            target = container;
        if (File.Exists(target) || Directory.Exists(target)) trash.Delete(target);
        _store.Delete(song.Id);
        Changed?.Invoke();
    }

    /// <summary>Marca as músicas que o YARG listou em badsongs.txt.</summary>
    public int ApplyBadSongs(IEnumerable<Game.BadSongEntry> entries)
    {
        var bad = entries.Select(e => e with { Path = e.Path.Replace('/', '\\').TrimEnd('\\') }).ToList();
        int marked = 0;
        foreach (var song in _store.GetAll())
        {
            bool rejected = bad.Any(b => Game.BadSongsFile.Matches(b, song.Path));
            var status = rejected ? "rejected" : song.YargStatus == "rejected" ? "unknown" : song.YargStatus;
            if (status != song.YargStatus)
            {
                _store.SetYargStatus(song.Id, status);
                if (rejected) marked++;
            }
        }
        Changed?.Invoke();
        return marked;
    }

    public int CountInstalledSince(DateTime since) => _store.CountInstalledSince(since);

    public static bool IsUnder(string path, string root)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        return full.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

using System.Collections.Concurrent;
using System.Text;

namespace Roadie.Core.Library;

public interface IHashCache
{
    bool TryGet(string path, long size, long modifiedTicks, out string hash);
    void Set(string path, long size, long modifiedTicks, string hash);
}

public sealed class MemoryHashCache : IHashCache
{
    private readonly ConcurrentDictionary<string, (long Size, long Ticks, string Hash)> _items = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGet(string path, long size, long modifiedTicks, out string hash)
    {
        if (_items.TryGetValue(path, out var item) && item.Size == size && item.Ticks == modifiedTicks)
        {
            hash = item.Hash;
            return true;
        }
        hash = string.Empty;
        return false;
    }

    public void Set(string path, long size, long modifiedTicks, string hash) => _items[path] = (size, modifiedTicks, hash);
}

public sealed record HashedUnit(string ContentId, IReadOnlyList<SongFileEntry> Files, long TotalBytes);

/// <summary>
/// Identidade baseada em conteúdo (seção 16.2): hash BLAKE3 de cada arquivo + manifesto ordenado.
/// Unidades de arquivo único (CON/.sng) ignoram o nome do arquivo, que varia entre computadores.
/// </summary>
public sealed class ContentHasher
{
    private static readonly HashSet<string> JunkFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumbs.db", "desktop.ini", ".ds_store",
    };

    private readonly IHashCache _cache;

    public ContentHasher(IHashCache cache) => _cache = cache;

    public static bool IsJunk(string fileName) =>
        JunkFiles.Contains(fileName) || fileName.StartsWith("._", StringComparison.Ordinal);

    public string HashFile(string path)
    {
        var info = new FileInfo(path);
        long ticks = info.LastWriteTimeUtc.Ticks;
        if (_cache.TryGet(info.FullName, info.Length, ticks, out var cached)) return cached;
        var hash = HashFileUncached(path);
        _cache.Set(info.FullName, info.Length, ticks, hash);
        return hash;
    }

    public static string HashFileUncached(string path)
    {
        using var hasher = Blake3.Hasher.New();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        var buffer = new byte[1 << 20];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hasher.Update(buffer.AsSpan(0, read));
        }
        return hasher.Finalize().ToString();
    }

    public static string HashBytes(ReadOnlySpan<byte> data) => Blake3.Hasher.Hash(data).ToString();

    /// <summary>Lista os arquivos de uma unidade (caminho relativo com "/").</summary>
    public static List<(string RelativePath, string FullPath)> ListFiles(string unitPath, SongKind kind)
    {
        if (kind is SongKind.Con or SongKind.Sng)
        {
            return [(Path.GetFileName(unitPath), Path.GetFullPath(unitPath))];
        }

        var root = Path.GetFullPath(unitPath);
        var list = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                 {
                     RecurseSubdirectories = true,
                     AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
                     IgnoreInaccessible = true,
                 }))
        {
            if (IsJunk(Path.GetFileName(file))) continue;
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            list.Add((relative, file));
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Item1.ToLowerInvariant(), b.Item1.ToLowerInvariant()));
        return list;
    }

    public HashedUnit HashUnit(string unitPath, SongKind kind, CancellationToken ct = default)
    {
        var files = new List<SongFileEntry>();
        var manifest = new StringBuilder();
        long total = 0;
        bool singleFile = kind is SongKind.Con or SongKind.Sng;
        foreach (var (relative, full) in ListFiles(unitPath, kind))
        {
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(full);
            var hash = HashFile(full);
            files.Add(new SongFileEntry(relative, info.Length, info.LastWriteTimeUtc.Ticks, hash));
            total += info.Length;
            manifest.Append(singleFile ? string.Empty : relative.ToLowerInvariant())
                .Append('\t').Append(info.Length).Append('\t').Append(hash).Append('\n');
        }
        var id = "b3:" + HashBytes(Encoding.UTF8.GetBytes(kind + "\n" + manifest));
        return new HashedUnit(id, files, total);
    }

    /// <summary>Mesma regra de identidade, a partir de um manifesto recebido de um peer.</summary>
    public static string ComputeContentId(SongKind kind, IEnumerable<(string RelativePath, long Size, string Hash)> files)
    {
        bool singleFile = kind is SongKind.Con or SongKind.Sng;
        var manifest = new StringBuilder();
        foreach (var (relative, size, hash) in files.OrderBy(f => f.RelativePath.ToLowerInvariant(), StringComparer.Ordinal))
        {
            manifest.Append(singleFile ? string.Empty : relative.ToLowerInvariant())
                .Append('\t').Append(size).Append('\t').Append(hash).Append('\n');
        }
        return "b3:" + HashBytes(Encoding.UTF8.GetBytes(kind + "\n" + manifest));
    }
}

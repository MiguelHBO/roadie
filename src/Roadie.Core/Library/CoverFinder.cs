using Roadie.Core.Formats;
using YARG.Core.IO;

namespace Roadie.Core.Library;

/// <summary>Localiza a capa de uma música sem alterar, mover ou renomear as imagens originais.</summary>
public static class CoverFinder
{
    private static readonly string[] Names =
    [
        "album.png", "album.jpg", "album.jpeg",
        "cover.png", "cover.jpg", "cover.jpeg",
        "folder.png", "folder.jpg", "folder.jpeg",
    ];

    public static string? FindInFolder(string folder)
    {
        foreach (var name in Names)
        {
            var path = Path.Combine(folder, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>Retorna o caminho da capa, extraindo para o cache quando ela está dentro de um pacote.</summary>
    public static string? Resolve(SongUnit unit, string contentId, string coverCacheDir)
    {
        try
        {
            switch (unit.Kind)
            {
                case SongKind.Folder:
                    return FindInFolder(unit.Path);
                case SongKind.Sng:
                    return ExtractFromSng(unit.Path, CachePath(coverCacheDir, contentId));
                default:
                    return ExtractFromPackage(unit.Path, CachePath(coverCacheDir, contentId));
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Capa não extraída de {Path}", unit.Path);
            return null;
        }
    }

    private static string CachePath(string dir, string contentId) =>
        Path.Combine(dir, contentId.Replace(':', '_') + ".png");

    private static string? ExtractFromPackage(string path, string target)
    {
        if (File.Exists(target)) return target;
        var package = SongPackage.TryOpen(path);
        var song = package?.ReadSongs().FirstOrDefault();
        if (package is null || song is null || !package.HasFile(song.AlbumArtPath)) return null;
        var png = XboxTexture.ToPng(package.ReadAllBytes(song.AlbumArtPath));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, png);
        return target;
    }

    private static string? ExtractFromSng(string path, string target)
    {
        if (File.Exists(target)) return target;
        var sng = SngFile.TryLoadFromFile(path, false);
        if (!sng.IsLoaded) return null;
        using (sng)
        {
            foreach (var name in Names)
            {
                if (!sng.TryGetListing(name, out var listing)) continue;
                using var data = sng.LoadAllBytes(listing);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, data.ReadOnlySpan.ToArray());
                return target;
            }
        }
        return null;
    }
}

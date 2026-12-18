using YARG.Core.IO;

namespace Roadie.Core.Formats;

/// <summary>
/// Acesso uniforme a um pacote Rock Band: CON/LIVE (arquivo único) ou ex-CON (pasta "songs" no disco).
/// Os caminhos internos sempre usam "/" e começam em "songs/".
/// </summary>
public interface ISongPackage
{
    string PackagePath { get; }
    bool HasFile(string internalPath);
    byte[] ReadAllBytes(string internalPath);
    Stream OpenRead(string internalPath);
    IReadOnlyList<RbSong> ReadSongs();
}

public static class SongPackage
{
    public const string DtaPath = "songs/songs.dta";

    /// <summary>Abre um CON/LIVE ou uma pasta ex-CON. Retorna null se não for um pacote válido.</summary>
    public static ISongPackage? TryOpen(string path)
    {
        if (Directory.Exists(path)) return ExConFolder.TryOpen(path);
        if (File.Exists(path)) return ConPackage.TryOpen(path);
        return null;
    }

    /// <summary>Verifica o cabeçalho do .mogg de cada música (sem ler o áudio inteiro).</summary>
    public static MoggHeader? ReadMoggHeader(ISongPackage package, RbSong song)
    {
        if (!package.HasFile(song.MoggPath)) return null;
        using var stream = package.OpenRead(song.MoggPath);
        return MoggHeader.Read(stream);
    }
}

public sealed class ConPackage : ISongPackage
{
    private readonly List<CONFileListing> _listings;

    private ConPackage(string path, List<CONFileListing> listings)
    {
        PackagePath = path;
        _listings = listings;
    }

    public string PackagePath { get; }

    public IReadOnlyList<string> FileNames => _listings.Where(l => !l.IsDirectory()).Select(l => l.Name).ToList();

    public static ConPackage? TryOpen(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var listings = CONFile.TryParseListings(path, fs);
            return listings is null ? null : new ConPackage(path, listings);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Não foi possível ler o pacote {Path}", path);
            return null;
        }
    }

    public bool HasFile(string internalPath) =>
        _listings.FindListing(internalPath, out var listing) && !listing.IsDirectory();

    public byte[] ReadAllBytes(string internalPath)
    {
        var listing = Find(internalPath);
        using var data = CONFileStream.LoadFile(PackagePath, listing);
        return data.ReadOnlySpan.ToArray();
    }

    public Stream OpenRead(string internalPath) => CONFileStream.CreateStream(PackagePath, Find(internalPath));

    public IReadOnlyList<RbSong> ReadSongs() =>
        HasFile(SongPackage.DtaPath) ? DtaSongReader.Parse(ReadAllBytes(SongPackage.DtaPath)) : [];

    private CONFileListing Find(string internalPath)
    {
        if (!_listings.FindListing(internalPath, out var listing) || listing.IsDirectory())
            throw new FileNotFoundException($"Arquivo '{internalPath}' não existe no pacote", internalPath);
        return listing;
    }
}

/// <summary>CON extraído: uma pasta chamada "songs" com songs.dta. Root é a pasta que contém "songs".</summary>
public sealed class ExConFolder : ISongPackage
{
    private ExConFolder(string songsFolder)
    {
        PackagePath = songsFolder;
        Root = Path.GetDirectoryName(Path.GetFullPath(songsFolder).TrimEnd(Path.DirectorySeparatorChar))!;
    }

    /// <summary>Pasta "songs".</summary>
    public string PackagePath { get; }

    public string Root { get; }

    public static ExConFolder? TryOpen(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        // Aceita tanto a pasta "songs" quanto a pasta que a contém.
        if (File.Exists(Path.Combine(full, "songs.dta")) &&
            string.Equals(Path.GetFileName(full), "songs", StringComparison.OrdinalIgnoreCase))
            return new ExConFolder(full);
        var inner = Path.Combine(full, "songs");
        if (File.Exists(Path.Combine(inner, "songs.dta"))) return new ExConFolder(inner);
        return null;
    }

    public bool HasFile(string internalPath) => File.Exists(Resolve(internalPath));

    public byte[] ReadAllBytes(string internalPath) => File.ReadAllBytes(Resolve(internalPath));

    public Stream OpenRead(string internalPath) =>
        new FileStream(Resolve(internalPath), FileMode.Open, FileAccess.Read, FileShare.Read);

    public IReadOnlyList<RbSong> ReadSongs() => DtaSongReader.ParseFile(Resolve(SongPackage.DtaPath));

    private string Resolve(string internalPath)
    {
        var relative = internalPath.Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(Root, relative));
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Caminho fora do pacote: " + internalPath);
        return full;
    }
}

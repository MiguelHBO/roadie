using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Roadie.Core.Formats;

namespace Roadie.Core.Library;

public sealed record SongMeta(
    string? Title,
    string? Artist,
    string? Album,
    string? Charter,
    string? Genre,
    int? Year,
    long? LengthMs,
    IReadOnlyList<PackSong> Songs,
    string Instruments,
    bool IsValid,
    string? Problem);

/// <summary>Lê metadados e valida uma unidade do jeito que o YARG espera.</summary>
public static partial class SongMetadataReader
{
    [GeneratedRegex(@"(\d{4})")]
    private static partial Regex YearPattern();

    public static SongMeta Read(SongUnit unit) => unit.Kind switch
    {
        SongKind.Folder => ReadFolder(unit.Path),
        SongKind.Sng => ReadSng(unit.Path),
        _ => ReadPackage(unit.Path),
    };

    public static SongMeta ReadFolder(string folder)
    {
        string? title = null, artist = null, album = null, charter = null, genre = null;
        int? year = null;
        long? length = null;
        var instruments = new List<string>();

        var iniPath = Path.Combine(folder, "song.ini");
        if (File.Exists(iniPath))
        {
            var ini = SongIni.Load(iniPath);
            title = Clean(ini["name"]);
            artist = Clean(ini["artist"]);
            album = Clean(ini["album"]);
            charter = Clean(ini["charter"] ?? ini["frets"]);
            genre = Clean(ini["genre"]);
            year = ParseYear(ini["year"]);
            length = ini.GetLong("song_length");
            foreach (var (key, label) in new[]
                     {
                         ("diff_guitar", "guitar"), ("diff_bass", "bass"), ("diff_drums", "drums"),
                         ("diff_keys", "keys"), ("diff_vocals", "vocals"),
                     })
            {
                if (ini.GetInt(key) is >= 0) instruments.Add(label);
            }
        }

        var chart = SongUnitFinder.ChartFiles.Select(c => Path.Combine(folder, c)).FirstOrDefault(File.Exists);
        if (chart is not null && chart.EndsWith(".chart", StringComparison.OrdinalIgnoreCase) && (title is null || artist is null))
        {
            var (chartName, chartArtist, chartCharter) = ReadChartHeader(chart);
            title ??= chartName;
            artist ??= chartArtist;
            charter ??= chartCharter;
        }

        string? problem = null;
        bool hasAudio = Directory.EnumerateFiles(folder)
            .Any(f => SongUnitFinder.AudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        if (chart is null) problem = "Sem chart (notes.mid ou notes.chart).";
        else if (!hasAudio) problem = "Sem arquivo de áudio.";
        else if (string.IsNullOrWhiteSpace(title)) problem = "Sem nome da música (song.ini → name).";

        return new SongMeta(title, artist, album, charter, genre, year, length,
            [new PackSong(title, artist, charter)], string.Join(',', instruments), problem is null, problem);
    }

    public static SongMeta ReadSng(string path)
    {
        try
        {
            var info = SngMetadata.Read(path);
            var m = info.Metadata;
            string? Get(string key) => m.TryGetValue(key, out var v) ? Clean(v) : null;
            var names = info.Files.Select(f => f.Name.ToLowerInvariant()).ToList();
            bool hasChart = names.Any(n => SongUnitFinder.ChartFiles.Contains(n));
            bool hasAudio = names.Any(n => SongUnitFinder.AudioExtensions.Contains(Path.GetExtension(n)));
            string? problem = !hasChart ? "Sem chart dentro do .sng." : !hasAudio ? "Sem áudio dentro do .sng." : null;
            var title = Get("name");
            var artist = Get("artist");
            var charter = Get("charter") ?? Get("frets");
            long? length = long.TryParse(Get("song_length"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null;
            return new SongMeta(title, artist, Get("album"), charter, Get("genre"), ParseYear(Get("year")), length,
                [new PackSong(title, artist, charter)], string.Empty, problem is null, problem);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or OverflowException)
        {
            return Invalid("Arquivo .sng corrompido: " + ex.Message);
        }
    }

    public static SongMeta ReadPackage(string path)
    {
        var package = SongPackage.TryOpen(path);
        if (package is null) return Invalid("Pacote corrompido ou incompleto.");
        IReadOnlyList<RbSong> songs;
        try
        {
            songs = package.ReadSongs();
        }
        catch (Exception ex)
        {
            return Invalid("songs.dta ilegível: " + ex.Message);
        }
        if (songs.Count == 0) return Invalid("Pacote sem músicas reconhecidas.");

        string? problem = null;
        foreach (var song in songs)
        {
            MoggHeader? header = null;
            try { header = SongPackage.ReadMoggHeader(package, song); }
            catch (Exception) { /* tratado abaixo */ }
            if (header is null) { problem = $"Áudio ausente em \"{song.Title}\"."; break; }
            if (header.Value.IsEncrypted) { problem = "Áudio criptografado — o YARG não carrega esta música."; break; }
        }

        var first = songs[0];
        var instruments = new List<string>();
        if (first.Ranks.GuitarTier >= 0) instruments.Add("guitar");
        if (first.Ranks.BassTier >= 0) instruments.Add("bass");
        if (first.Ranks.DrumsTier >= 0) instruments.Add("drums");
        if (first.Ranks.KeysTier >= 0) instruments.Add("keys");
        if (first.Ranks.VocalsTier >= 0) instruments.Add("vocals");

        return new SongMeta(first.Title, first.Artist, first.Album, first.Charter, first.Genre, first.Year, first.SongLengthMs,
            songs.Select(s => new PackSong(s.Title, s.Artist, s.Charter)).ToList(),
            string.Join(',', instruments), problem is null, problem);
    }

    private static SongMeta Invalid(string problem) =>
        new(null, null, null, null, null, null, null, [], string.Empty, false, problem);

    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = SafeNames.StripTags(value).Trim();
        return text.Length == 0 ? null : text;
    }

    private static int? ParseYear(string? value)
    {
        if (value is null) return null;
        var match = YearPattern().Match(value);
        return match.Success ? int.Parse(match.Value, CultureInfo.InvariantCulture) : null;
    }

    private static (string? Name, string? Artist, string? Charter) ReadChartHeader(string chartPath)
    {
        string? name = null, artist = null, charter = null;
        bool inSong = false;
        foreach (var raw in File.ReadLines(chartPath, Encoding.UTF8).Take(200))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { inSong = line.Equals("[Song]", StringComparison.OrdinalIgnoreCase); continue; }
            if (!inSong) continue;
            if (line == "}") break;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim().Trim('"');
            if (key.Equals("Name", StringComparison.OrdinalIgnoreCase)) name = Clean(value);
            else if (key.Equals("Artist", StringComparison.OrdinalIgnoreCase)) artist = Clean(value);
            else if (key.Equals("Charter", StringComparison.OrdinalIgnoreCase)) charter = Clean(value);
        }
        return (name, artist, charter);
    }
}

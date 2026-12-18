using System.Globalization;
using Roadie.Core.Conversion;
using Roadie.Core.Formats;

namespace Roadie.Converter;

/// <summary>Gera o song.ini a partir de uma entrada do songs.dta (RF-CNV-005).</summary>
public static class SongIniBuilder
{
    private static readonly Dictionary<string, string> Genres = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alternative"] = "Alternative", ["blues"] = "Blues", ["classical"] = "Classical",
        ["classicrock"] = "Classic Rock", ["country"] = "Country", ["emo"] = "Emo", ["fusion"] = "Fusion",
        ["glam"] = "Glam", ["grunge"] = "Grunge", ["hiphoprap"] = "Hip-Hop/Rap", ["indierock"] = "Indie Rock",
        ["inspirational"] = "Inspirational", ["jazz"] = "Jazz", ["jrock"] = "J-Rock", ["latin"] = "Latin",
        ["metal"] = "Metal", ["new_wave"] = "New Wave", ["novelty"] = "Novelty", ["numetal"] = "Nu-Metal",
        ["popdanceelectronic"] = "Pop/Dance/Electronic", ["poprock"] = "Pop-Rock", ["prog"] = "Prog Rock",
        ["punk"] = "Punk", ["rbsoulfunk"] = "R&B/Soul/Funk", ["reggaeska"] = "Reggae/Ska", ["rock"] = "Rock",
        ["southernrock"] = "Southern Rock", ["world"] = "World", ["other"] = "Other",
    };

    public static SongIni Build(RbSong song, ConversionOptions options)
    {
        var ini = new SongIni();
        ini["name"] = song.Title ?? song.ShortName;
        ini["artist"] = song.Artist;
        ini["album"] = song.Album;
        ini["genre"] = GenreName(options.UseSubgenre && song.Subgenre is not null ? song.Subgenre : song.Genre);
        ini.Set("year", song.Year);
        ini["charter"] = song.Charter;
        ini.Set("song_length", song.SongLengthMs);
        ini.Set("preview_start_time", song.PreviewStartMs);
        ini.Set("album_track", song.AlbumTrack);

        var r = song.Ranks;
        ini.Set("diff_band", r.BandTier);
        ini.Set("diff_guitar", r.GuitarTier);
        ini.Set("diff_bass", r.BassTier);
        ini.Set("diff_drums", r.DrumsTier);
        ini.Set("diff_drums_real", r.ProDrumsTier >= 0 ? r.ProDrumsTier : r.DrumsTier);
        ini.Set("diff_keys", r.KeysTier);
        ini.Set("diff_keys_real", r.ProKeysTier);
        ini.Set("diff_vocals", r.VocalsTier);
        ini.Set("diff_vocals_harm", r.HarmonyTier);
        ini.Set("diff_guitar_real", r.ProGuitarTier);
        ini.Set("diff_bass_real", r.ProBassTier);

        // Charts do Rock Band sempre têm marcadores de pratos (tom markers).
        if (song.DrumChannels.Length > 0 || r.DrumsTier >= 0) ini.Set("pro_drums", true);
        ini["loading_phrase"] = song.LoadingPhrase is { Length: > 0 } phrase ? SafeNames.StripTags(phrase) : null;
        if (options.WriteHopoThreshold && song.HopoThreshold is > 0)
            ini.Set("hopo_frequency", song.HopoThreshold);
        ini["icon"] = IconFor(song.Source);
        return ini;
    }

    public static string? GenreName(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol)) return null;
        var s = symbol.Trim();
        if (s.StartsWith("subgenre_", StringComparison.OrdinalIgnoreCase)) s = s["subgenre_".Length..];
        if (Genres.TryGetValue(s, out var name)) return name;
        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.Replace('_', ' '));
    }

    /// <summary>Ícone de fonte (rb1, rb2, rb3, rbn) a partir do game_origin do DTA; null quando desconhecido.</summary>
    public static string? IconFor(string? source) => source?.ToLowerInvariant() switch
    {
        "rb1" or "rb1_dlc" => "rb1",
        "rb2" or "rb2_dlc" => "rb2",
        "rb3" or "rb3_dlc" => "rb3",
        "ugc" or "ugc_plus" or "ugc1" or "ugc2" => "rbn",
        _ => null,
    };
}

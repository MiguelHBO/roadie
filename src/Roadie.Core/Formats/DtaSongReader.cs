using YARG.Core.IO;
using YARG.Core.Song;

namespace Roadie.Core.Formats;

/// <summary>
/// Lê o songs.dta com o mesmo parser do YARG (YARG.Core), garantindo que o launcher
/// entende o pacote do mesmo jeito que o jogo.
/// </summary>
public static class DtaSongReader
{
    public static IReadOnlyList<RbSong> Parse(byte[] dta)
    {
        using var stream = new MemoryStream(dta, writable: false);
        using var data = FixedArray.Read(stream, dta.Length);
        return Parse(data);
    }

    public static IReadOnlyList<RbSong> ParseFile(string path) => Parse(File.ReadAllBytes(path));

    private static IReadOnlyList<RbSong> Parse(FixedArray<byte> data)
    {
        var songs = new List<RbSong>();
        var container = YARGDTAReader.Create(data);
        while (YARGDTAReader.StartNode(ref container))
        {
            string nodeName = YARGDTAReader.GetNameOfNode(ref container, true);
            try
            {
                // O container é copiado: o DTAEntry lê o nó sem mover o cursor externo.
                var entry = DTAEntry.Create(nodeName, container);
                if (!string.IsNullOrEmpty(entry.Location))
                {
                    songs.Add(ToSong(nodeName, entry));
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Nó {Node} do songs.dta não pôde ser lido", nodeName);
            }
            YARGDTAReader.EndNode(ref container);
        }
        return songs;
    }

    private static RbSong ToSong(string nodeName, DTAEntry e)
    {
        var enc = e.MetadataEncoding;
        string? Text(TextSpan? span) => span is { } s && !s.IsEmpty ? s.GetString(enc).Trim() : null;

        var indices = e.Indices ?? RBAudio<int>.Empty;
        var i = e.Intensities;
        return new RbSong
        {
            NodeName = nodeName,
            Location = e.Location!,
            Title = Text(e.Name),
            Artist = Text(e.Artist),
            Album = Text(e.Album),
            Charter = Text(e.Charter),
            Genre = e.Genre,
            Subgenre = e.Subgenre,
            Year = e.YearAsNumber,
            AlbumTrack = e.AlbumTrack,
            SongLengthMs = e.SongLength,
            PreviewStartMs = e.Preview?.Start,
            PreviewEndMs = e.Preview?.End,
            LoadingPhrase = Text(e.LoadingPhrase),
            HopoThreshold = e.HopoThreshold,
            VocalGender = e.VocalGender switch
            {
                RbVocalGender.Male => "male",
                RbVocalGender.Female => "female",
                _ => null,
            },
            Source = e.Source,
            Ranks = new RbRanks(
                i.Band, i.FiveFretGuitar, i.FiveFretBass, i.FourLaneDrums, i.Keys, i.LeadVocals,
                i.HarmonyVocals, i.ProGuitar, i.ProBass, i.ProKeys, i.ProDrums),
            DrumChannels = indices.Drums ?? [],
            BassChannels = indices.Bass ?? [],
            GuitarChannels = indices.Guitar ?? [],
            KeysChannels = indices.Keys ?? [],
            VocalsChannels = indices.Vocals ?? [],
            CrowdChannels = e.CrowdChannels ?? [],
            Pans = e.Pans ?? [],
            Volumes = e.Volumes ?? [],
        };
    }
}

namespace Roadie.Core.Formats;

/// <summary>Uma música descrita no songs.dta de um pacote Rock Band (CON/LIVE ou ex-CON).</summary>
public sealed record RbSong
{
    public required string NodeName { get; init; }

    /// <summary>Ex.: "songs/flowerhurricane/flowerhurricane".</summary>
    public required string Location { get; init; }

    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? Charter { get; init; }
    public string? Genre { get; init; }
    public string? Subgenre { get; init; }
    public int? Year { get; init; }
    public int? AlbumTrack { get; init; }
    public long? SongLengthMs { get; init; }
    public long? PreviewStartMs { get; init; }
    public long? PreviewEndMs { get; init; }
    public string? LoadingPhrase { get; init; }
    public long? HopoThreshold { get; init; }
    public string? VocalGender { get; init; }
    public string? Source { get; init; }

    public RbRanks Ranks { get; init; } = RbRanks.None;

    public int[] DrumChannels { get; init; } = [];
    public int[] BassChannels { get; init; } = [];
    public int[] GuitarChannels { get; init; } = [];
    public int[] KeysChannels { get; init; } = [];
    public int[] VocalsChannels { get; init; } = [];
    public int[] CrowdChannels { get; init; } = [];
    public float[] Pans { get; init; } = [];
    public float[] Volumes { get; init; } = [];

    public int ChannelCount => Pans.Length;

    /// <summary>Nome curto da pasta interna (último segmento do Location).</summary>
    public string ShortName
    {
        get
        {
            var parts = Location.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[^1] : NodeName;
        }
    }

    /// <summary>Pasta interna do pacote, ex.: "songs/flowerhurricane".</summary>
    public string InternalFolder
    {
        get
        {
            var slash = Location.LastIndexOf('/');
            return slash > 0 ? Location[..slash] : Location;
        }
    }

    public string MidiPath => Location + ".mid";
    public string MoggPath => Location + ".mogg";
    public string AlbumArtPath => $"{InternalFolder}/gen/{ShortName}_keep.png_xbox";
}

/// <summary>
/// Ranks brutos do DTA (-1 = ausente) e conversão para tiers 0–6 usados no song.ini.
/// Tabelas iguais às do YARG.Core (SongEntry.RBCON).
/// </summary>
public sealed record RbRanks(
    int Band, int Guitar, int Bass, int Drums, int Keys, int Vocals,
    int Harmony, int ProGuitar, int ProBass, int ProKeys, int ProDrums)
{
    public static readonly RbRanks None = new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1);

    private static readonly int[] BandMap = [163, 215, 243, 267, 292, 345];
    private static readonly int[] GuitarMap = [139, 176, 221, 267, 333, 409];
    private static readonly int[] BassMap = [135, 181, 228, 293, 364, 436];
    private static readonly int[] DrumMap = [124, 151, 178, 242, 345, 448];
    private static readonly int[] KeysMap = [153, 211, 269, 327, 385, 443];
    private static readonly int[] VocalsMap = [132, 175, 218, 279, 353, 427];
    private static readonly int[] RealGuitarMap = [150, 205, 264, 323, 382, 442];
    private static readonly int[] RealBassMap = [150, 208, 267, 325, 384, 442];

    /// <summary>Rank &lt;= 0 significa "sem a parte" no Rock Band → -1 no song.ini.</summary>
    public static int ToTier(int rank, int[] map)
    {
        if (rank <= 0) return -1;
        int tier = 0;
        while (tier < 6 && map[tier] <= rank) tier++;
        return tier;
    }

    public int BandTier => ToTier(Band, BandMap);
    public int GuitarTier => ToTier(Guitar, GuitarMap);
    public int BassTier => ToTier(Bass, BassMap);
    public int DrumsTier => ToTier(Drums, DrumMap);
    public int KeysTier => ToTier(Keys, KeysMap);
    public int VocalsTier => ToTier(Vocals, VocalsMap);
    public int HarmonyTier => ToTier(Harmony, VocalsMap);
    public int ProGuitarTier => ToTier(ProGuitar, RealGuitarMap);
    public int ProBassTier => ToTier(ProBass, RealBassMap);
    public int ProKeysTier => ToTier(ProKeys, KeysMap);
    public int ProDrumsTier => ToTier(ProDrums, DrumMap);
}

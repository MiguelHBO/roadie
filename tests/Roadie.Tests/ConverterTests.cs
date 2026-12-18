using Roadie.Converter;
using Roadie.Core.Conversion;
using Roadie.Core.Formats;
using Roadie.Core.Library;
using Roadie.Core.Settings;

namespace Roadie.Tests;

public class ConverterTests
{
    [Fact]
    public void Bateria_e_dividida_como_no_yarg()
    {
        RbSong Song(int[] drums) => new()
        {
            NodeName = "x", Location = "songs/x/x", DrumChannels = drums,
            Pans = new float[8], Volumes = new float[8],
        };
        string Names(int[] drums) => string.Join(",", StemPlanner.Plan(Song(drums), 8, AudioMode.Stems)
            .Where(p => p.Name.StartsWith("drums")).Select(p => $"{p.Name}:{string.Join("", p.Channels.Select(c => c.Channel))}"));

        Assert.Equal("drums:01", Names([0, 1]));
        Assert.Equal("drums_1:0,drums_2:12", Names([0, 1, 2]));
        Assert.Equal("drums_1:0,drums_2:1,drums_3:23", Names([0, 1, 2, 3]));
        Assert.Equal("drums_1:0,drums_2:12,drums_3:34", Names([0, 1, 2, 3, 4]));
        Assert.Equal("drums_1:01,drums_2:23,drums_3:45", Names([0, 1, 2, 3, 4, 5]));
    }

    [Fact]
    public void Backing_recebe_canais_sem_instrumento_e_estereo_junta_tudo()
    {
        var song = new RbSong
        {
            NodeName = "x", Location = "songs/x/x", DrumChannels = [0, 1], GuitarChannels = [2], CrowdChannels = [5],
            Pans = new float[6], Volumes = new float[6],
        };
        var stems = StemPlanner.Plan(song, 6, AudioMode.Stems);
        Assert.Equal(["drums", "guitar", "crowd", "song"], stems.Select(s => s.Name));
        Assert.Equal([3, 4], stems.Single(s => s.Name == "song").Channels.Select(c => c.Channel));

        var stereo = Assert.Single(StemPlanner.Plan(song, 6, AudioMode.Stereo));
        Assert.Equal([0, 1, 2, 3, 4], stereo.Channels.Select(c => c.Channel));
    }

    [Fact]
    public void Pan_de_potencia_constante_e_volume_em_db()
    {
        var song = new RbSong { NodeName = "x", Location = "songs/x/x", Pans = [-1f, 0f, 1f], Volumes = [0f, 0f, -6f] };
        var left = StemPlanner.ChannelGain(song, 0);
        var center = StemPlanner.ChannelGain(song, 1);
        var right = StemPlanner.ChannelGain(song, 2);
        Assert.Equal(1f, left.Left, 3);
        Assert.Equal(0f, left.Right, 3);
        Assert.Equal(0.7071f, center.Left, 3);
        Assert.Equal(0.7071f, center.Right, 3);
        Assert.Equal(0f, right.Left, 3);
        Assert.Equal(0.501f, right.Right, 2);
    }

    [Fact]
    public void Opus_sai_sincronizado_com_a_entrada()
    {
        // 0,5 s de silêncio e depois um tom: o início do tom precisa cair em 0,5 s também na saída
        // (sem o atraso do lookahead do encoder nem do resampler).
        const int rate = 44100;
        int frames = rate;
        var left = new float[frames];
        var right = new float[frames];
        for (int i = rate / 2; i < frames; i++)
            left[i] = right[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * (i - rate / 2) / rate));

        var ms = new MemoryStream();
        var writer = new OggOpusWriter(ms, rate, 128);
        for (int off = 0; off < frames; off += 4410)
        {
            int n = Math.Min(4410, frames - off);
            writer.Write(left[off..(off + n)], right[off..(off + n)], n);
        }
        writer.Finish();

        var decoded = OpusTestReader.Decode(ms.ToArray());
        Assert.Equal(2, decoded.Channels);
        Assert.Equal(rate, decoded.InputRate);
        Assert.True(decoded.PreSkip > 0);
        Assert.InRange(decoded.Frames, 48000 - 2, 48000 + 2);

        int onset = Array.FindIndex(decoded.Interleaved, s => Math.Abs(s) > 0.2f) / 2;
        Assert.InRange(onset, 24000 - 32, 24000 + 32); // ±0,7 ms
        Assert.InRange(decoded.Peak, 0.4f, 0.65f);
    }

    [Fact]
    public async Task Converte_con_multicanal_em_stems_opus()
    {
        using var tmp = new TempDir();
        var con = tmp.File("teste_rb3con", Fixtures.Con(Fixtures.PackageFiles(seconds: 0.2)));
        // O OGG do fixture é estéreo; o PCM de 6 canais (com plateia silenciosa) é injetado no decodificador.
        var engine = new NativeConversionEngine(_ => new SyntheticPcm(6, 1.0, c => c != 5));

        var result = await engine.ConvertAsync(new ConversionRequest { Input = con, OutputDir = tmp.Sub("out") }, null, default);

        Assert.True(result.Success, result.Message);
        var song = Assert.Single(result.Songs);
        Assert.True(song.Success, song.Message);
        var folder = song.OutputPath!;
        Assert.EndsWith("Artista X - Musica de Teste (Charter Y)", folder);

        var files = Directory.GetFiles(folder).Select(Path.GetFileName).ToHashSet();
        Assert.Contains("notes.mid", files);
        Assert.Contains("song.ini", files);
        Assert.Contains("album.png", files);
        foreach (var stem in new[] { "drums.opus", "bass.opus", "guitar.opus", "vocals.opus", "song.opus" })
            Assert.Contains(stem, files);
        Assert.DoesNotContain("crowd.opus", files); // plateia silenciosa é descartada

        var guitar = OpusTestReader.Decode(Path.Combine(folder, "guitar.opus"));
        Assert.InRange(guitar.Seconds, 0.99, 1.01);
        // Guitarra = canal 2, pan -1 (todo à esquerda), 0,4 de amplitude.
        float leftPeak = guitar.Interleaved.Where((_, i) => i % 2 == 0).Max(Math.Abs);
        float rightPeak = guitar.Interleaved.Where((_, i) => i % 2 == 1).Max(Math.Abs);
        Assert.InRange(leftPeak, 0.3f, 0.5f);
        Assert.True(rightPeak < 0.05f, $"vazamento para a direita: {rightPeak}");

        var ini = SongIni.Load(Path.Combine(folder, "song.ini"));
        Assert.Equal("Musica de Teste", ini["name"]);
        Assert.Equal("Artista X", ini["artist"]);
        Assert.Equal("Charter Y", ini["charter"]);
        Assert.Equal("Rock", ini["genre"]);
        Assert.Equal(3, ini.GetInt("diff_guitar"));
        Assert.Equal(-1, ini.GetInt("diff_keys"));
        Assert.Equal("True", ini["pro_drums"]);
        Assert.Equal(1000, ini.GetInt("preview_start_time"));

        // O resultado precisa ser reconhecido como música válida pelo próprio scanner.
        var meta = SongMetadataReader.Read(new SongUnit(folder, SongKind.Folder));
        Assert.True(meta.IsValid, meta.Problem);
    }

    [Fact]
    public async Task Decodifica_mogg_real_com_nvorbis()
    {
        using var tmp = new TempDir();
        var con = tmp.File("estereo_rb3con", Fixtures.Con(Fixtures.PackageFiles(0x0A, 1.0, Fixtures.StereoSong())));

        var result = await new NativeConversionEngine().ConvertAsync(
            new ConversionRequest { Input = con, OutputDir = tmp.Sub("out") }, null, default);

        var song = Assert.Single(result.Songs);
        Assert.True(song.Success, song.Message);
        var stems = Directory.GetFiles(song.OutputPath!, "*.opus").Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["guitar.opus", "song.opus"], stems);
        var guitar = OpusTestReader.Decode(Path.Combine(song.OutputPath!, "guitar.opus"));
        Assert.InRange(guitar.Seconds, 0.9, 1.05);
        Assert.True(guitar.Peak > 0.2f);
    }

    [Fact]
    public async Task Converte_pack_ex_con_com_duas_musicas_em_estereo()
    {
        using var tmp = new TempDir();
        var songs = Fixtures.ExCon(tmp.Sub("pack"), Fixtures.PackageFiles(0x0A, 0.2,
            Fixtures.StandardSong("um", "Primeira"), Fixtures.StandardSong("dois", "Segunda")));
        var engine = new NativeConversionEngine(_ => new SyntheticPcm(6, 0.5));
        var request = new ConversionRequest
        {
            Input = songs,
            OutputDir = tmp.Sub("out"),
            Options = new ConversionOptions { AudioMode = AudioMode.Stereo, AudioQuality = 3 },
        };

        var result = await engine.ConvertAsync(request, null, default);

        Assert.True(result.Success);
        Assert.Equal(2, result.Songs.Count(s => s.Success));
        foreach (var s in result.Songs)
            Assert.Equal(["song.opus"], Directory.GetFiles(s.OutputPath!, "*.opus").Select(Path.GetFileName));
    }

    [Fact]
    public async Task Mogg_criptografado_falha_com_codigo_proprio()
    {
        using var tmp = new TempDir();
        var con = tmp.File("cripto_rb3con", Fixtures.Con(Fixtures.PackageFiles(moggVersion: 0x0B)));
        var result = await new NativeConversionEngine().ConvertAsync(
            new ConversionRequest { Input = con, OutputDir = tmp.Sub("out") }, null, default);

        Assert.False(result.Success);
        Assert.Equal(ConversionErrors.EncryptedAudio, result.ErrorCode);
        Assert.Empty(Directory.GetDirectories(Path.Combine(tmp.Path, "out")));
    }

    [Fact]
    public async Task Pacote_corrompido_falha_sem_excecao()
    {
        using var tmp = new TempDir();
        var bad = tmp.File("ruim_rb3con", [.. "CON "u8, .. new byte[0xD000]]);
        var result = await new NativeConversionEngine().ConvertAsync(
            new ConversionRequest { Input = bad, OutputDir = tmp.Sub("out") }, null, default);
        Assert.False(result.Success);
        Assert.Equal(ConversionErrors.CorruptPackage, result.ErrorCode);
    }

    [Fact]
    public async Task Sidecar_executa_o_conversor_em_outro_processo()
    {
        var host = FindHost();
        Assert.NotNull(host);

        using var tmp = new TempDir();
        var con = tmp.File("teste_rb3con", Fixtures.Con(Fixtures.PackageFiles(0x0A, 0.5, Fixtures.StereoSong())));
        var engine = new SidecarConversionEngine(host!, TimeSpan.FromMinutes(2));
        var events = new List<ConversionEvent>();

        var result = await engine.ConvertAsync(new ConversionRequest { Input = con, OutputDir = tmp.Sub("out") },
            new SyncProgress<ConversionEvent>(events.Add), default);

        Assert.True(result.Success, result.Message);
        Assert.Contains(events, e => e.Type == ConversionEventType.Song);
        Assert.True(Directory.Exists(Assert.Single(result.Songs).OutputPath));
    }

    [Fact]
    public async Task Sidecar_ausente_vira_erro_amigavel()
    {
        var engine = new SidecarConversionEngine(Path.Combine(Path.GetTempPath(), "nao-existe.exe"));
        var result = await engine.ConvertAsync(new ConversionRequest { Input = "x", OutputDir = "y" }, null, default);
        Assert.Equal(ConversionErrors.EngineMissing, result.ErrorCode);
    }

    internal static string? FindHost()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Roadie.sln"))) dir = dir.Parent;
        if (dir is null) return null;
        var bin = Path.Combine(dir.FullName, "src", "Roadie.ConverterHost", "bin");
        if (!Directory.Exists(bin)) return null;
        return Directory.GetFiles(bin, "Roadie.ConverterHost.exe", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }
}

public sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly object _gate = new();
    public void Report(T value) { lock (_gate) handler(value); }
}

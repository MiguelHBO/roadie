using Roadie.Core.Formats;
using Roadie.Core.Library;

namespace Roadie.Tests;

public class PackageTests
{
    [Fact]
    public void Dta_e_lido_com_o_parser_do_yarg()
    {
        var dta = System.Text.Encoding.Latin1.GetBytes(Fixtures.Dta(Fixtures.StandardSong()));
        var songs = DtaSongReader.Parse(dta);
        var song = Assert.Single(songs);
        Assert.Equal("Musica de Teste", song.Title);
        Assert.Equal("Artista X", song.Artist);
        Assert.Equal("Charter Y", song.Charter);
        Assert.Equal("songs/testsong/testsong", song.Location);
        Assert.Equal([0], song.DrumChannels);
        Assert.Equal([5], song.CrowdChannels);
        Assert.Equal(6, song.ChannelCount);
        Assert.Equal(2020, song.Year);
        // guitar 221 → tier 3; drums 124 → tier 1; keys 0 → sem a parte.
        Assert.Equal(3, song.Ranks.GuitarTier);
        Assert.Equal(1, song.Ranks.DrumsTier);
        Assert.Equal(-1, song.Ranks.KeysTier);
        Assert.Equal("songs/testsong/gen/testsong_keep.png_xbox", song.AlbumArtPath);
    }

    [Fact]
    public void Pacote_con_sintetico_e_lido_pelo_yarg_core()
    {
        using var tmp = new TempDir();
        var files = Fixtures.PackageFiles();
        var path = tmp.File("teste_rb3con", Fixtures.Con(files));

        Assert.Equal(SongKind.Con, SongUnitFinder.ClassifyFile(path));
        var package = SongPackage.TryOpen(path);
        Assert.NotNull(package);
        var song = Assert.Single(package!.ReadSongs());
        Assert.Equal("Musica de Teste", song.Title);
        Assert.Equal(files.First(f => f.Path.EndsWith(".mid")).Data, package.ReadAllBytes(song.MidiPath));
        Assert.False(SongPackage.ReadMoggHeader(package, song)!.Value.IsEncrypted);

        var meta = SongMetadataReader.Read(new SongUnit(path, SongKind.Con));
        Assert.True(meta.IsValid, meta.Problem);
        Assert.Equal("Artista X", meta.Artist);
    }

    [Fact]
    public void Ex_con_e_reconhecido_na_varredura()
    {
        using var tmp = new TempDir();
        var songs = Fixtures.ExCon(tmp.Sub("pack"), Fixtures.PackageFiles());
        var unit = Assert.Single(SongUnitFinder.Find(tmp.Path));
        Assert.Equal(SongKind.ExCon, unit.Kind);
        Assert.Equal(songs, unit.Path);
        Assert.True(SongMetadataReader.Read(unit).IsValid);
    }

    [Fact]
    public void Mogg_criptografado_marca_pacote_invalido()
    {
        using var tmp = new TempDir();
        var path = tmp.File("cripto_rb3con", Fixtures.Con(Fixtures.PackageFiles(moggVersion: 0x0B)));
        var meta = SongMetadataReader.Read(new SongUnit(path, SongKind.Con));
        Assert.False(meta.IsValid);
        Assert.Contains("criptografado", meta.Problem);
    }

    [Fact]
    public void Capa_interna_do_con_vai_para_o_cache()
    {
        using var tmp = new TempDir();
        var path = tmp.File("capa_rb3con", Fixtures.Con(Fixtures.PackageFiles()));
        var cover = CoverFinder.Resolve(new SongUnit(path, SongKind.Con), "b3:abc", tmp.Sub("cache"));
        Assert.NotNull(cover);
        Assert.True(File.Exists(cover));
    }

    [Fact]
    public void Identidade_por_conteudo_ignora_nome_da_pasta()
    {
        using var tmp = new TempDir();
        var a = Fixtures.PcSong(Path.Combine(tmp.Path, "A"));
        var b = Path.Combine(tmp.Path, "Outro nome");
        Directory.CreateDirectory(b);
        foreach (var f in Directory.GetFiles(a)) File.Copy(f, Path.Combine(b, Path.GetFileName(f)));

        var hasher = new ContentHasher(new MemoryHashCache());
        var ha = hasher.HashUnit(a, SongKind.Folder);
        var hb = hasher.HashUnit(b, SongKind.Folder);
        Assert.Equal(ha.ContentId, hb.ContentId);
        Assert.Equal(ha.ContentId, ContentHasher.ComputeContentId(SongKind.Folder, ha.Files.Select(f => (f.RelativePath, f.Size, f.Hash))));

        File.AppendAllText(Path.Combine(b, "song.ini"), "delay = 10\r\n");
        Assert.NotEqual(ha.ContentId, hasher.HashUnit(b, SongKind.Folder).ContentId);
    }
}

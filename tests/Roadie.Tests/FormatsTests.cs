using System.Text;
using Roadie.Core.Formats;
using Roadie.Core.Library;

namespace Roadie.Tests;

public class FormatsTests
{
    [Fact]
    public void Detecta_tipo_pelo_conteudo_e_extensao_perigosa_vence()
    {
        using var tmp = new TempDir();
        var con = tmp.File("FlowerInAHurricane_rb3con", Fixtures.Con(Fixtures.PackageFiles()));
        var exeDisfarcado = tmp.File("musica.ogg", [.. "MZ"u8, 0, 0, 0, 0, 0, 0]);
        var bat = tmp.File("instalar.bat", "@echo off"u8.ToArray());
        var sng = tmp.File("x.sng", [.. "SNGPKG"u8, 1, 0, 0, 0]);

        Assert.Equal(FileKind.StfsCon, FileSignature.Detect(con));
        Assert.Equal(FileKind.Executable, FileSignature.Detect(exeDisfarcado));
        Assert.Equal(FileKind.Script, FileSignature.Detect(bat));
        Assert.Equal(FileKind.Sng, FileSignature.Detect(sng));
        Assert.True(FileSignature.IsDangerous(exeDisfarcado));
    }

    [Theory]
    [InlineData(0x0A, false)]
    [InlineData(0xF0, false)]
    [InlineData(0x0B, true)]
    [InlineData(0x0D, true)]
    public void Mogg_criptografado_segue_a_regra_do_yarg(int version, bool encrypted)
    {
        var header = MoggHeader.Read(Fixtures.Mogg([1, 2, 3], version));
        Assert.Equal(encrypted, header.IsEncrypted);
        Assert.Equal(32, header.OggOffset);
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("aux.txt", "_aux.txt")]
    [InlineData("AC/DC - Back: In Black?", "AC-DC - Back In Black")]
    [InlineData("  nome com espaço final. ", "nome com espaço final")]
    [InlineData("", "Sem nome")]
    public void Nomes_seguros_para_o_windows(string input, string expected) =>
        Assert.Equal(expected, SafeNames.Sanitize(input));

    [Fact]
    public void Nome_de_pasta_padrao_e_sufixo_de_colisao()
    {
        using var tmp = new TempDir();
        var name = SafeNames.SongFolderName("<b>Artista</b>", "Música", "Charter");
        Assert.Equal("Artista - Música (Charter)", name);

        Directory.CreateDirectory(Path.Combine(tmp.Path, name));
        Assert.EndsWith("Artista - Música (Charter) (2)", SafeNames.UniquePath(tmp.Path, name));

        File.WriteAllText(Path.Combine(tmp.Path, "a.sng"), "");
        Assert.EndsWith("a (2).sng", SafeNames.UniquePath(tmp.Path, "a.sng"));
    }

    [Fact]
    public void SongIni_preserva_ordem_e_remove_chave_nula()
    {
        var ini = SongIni.Parse("[song]\nname = A\nartist = B\ndelay = 0\n");
        ini["artist"] = null;
        ini.Set("diff_guitar", 4);
        var text = ini.Serialize();
        Assert.Contains("name = A", text);
        Assert.DoesNotContain("artist", text);
        Assert.Equal(4, SongIni.Parse(text).GetInt("diff_guitar"));
    }

    [Theory]
    [InlineData("The Beatles", "Beatles")]
    [InlineData("Beyoncé feat. Jay-Z", "beyonce")]
    [InlineData("Simon & Garfunkel", "simon and garfunkel")]
    public void Chave_logica_normaliza(string artist, string expectedArtist)
    {
        var key = LogicalKey.From(artist, "Song", "X");
        Assert.StartsWith(expectedArtist.ToLowerInvariant() + "|", key);
    }

    [Fact]
    public void Textura_xbox_vira_png()
    {
        var png = XboxTexture.ToPng(Fixtures.XboxDxt1(16, 16, 0xF800));
        Assert.True(png.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        var image = XboxTexture.Decode(Fixtures.XboxDxt1(8, 8, 0xF800));
        Assert.Equal(8, image.Width);
        // 0xF800 em RGB565 = vermelho puro.
        Assert.Equal(255, image.Rgba[0]);
        Assert.Equal(0, image.Rgba[1]);
        Assert.Equal(0, image.Rgba[2]);
    }

    [Fact]
    public void Sng_escrito_e_lido()
    {
        using var ms = new MemoryStream();
        SngMetadata.Write(ms, new Dictionary<string, string> { ["name"] = "Música", ["artist"] = "Banda" },
            [("notes.chart", Encoding.UTF8.GetBytes("[Song]")), ("song.ogg", Fixtures.Ogg(2, 0.1))]);
        ms.Position = 0;
        var info = SngMetadata.Read(ms);
        Assert.Equal("Música", info.Metadata["name"]);
        Assert.Equal(2, info.Files.Count);
    }
}

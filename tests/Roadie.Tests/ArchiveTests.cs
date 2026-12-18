using System.IO.Compression;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;

namespace Roadie.Tests;

public class ArchiveTests
{
    internal static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(data);
            }
        }
        return ms.ToArray();
    }

    internal static (string, byte[])[] PcSongEntries(string folder, string title = "Musica PC")
    {
        using var tmp = new TempDir();
        var dir = Fixtures.PcSong(Path.Combine(tmp.Path, "x"), title);
        return Directory.GetFiles(dir).Select(f => ($"{folder}/{Path.GetFileName(f)}", File.ReadAllBytes(f))).ToArray();
    }

    [Fact]
    public void Extrai_com_protecoes_de_seguranca()
    {
        using var tmp = new TempDir();
        var archive = tmp.File("pack.zip", Zip([
            .. PcSongEntries("Banda - Musica"),
            ("../fora.txt", "zip-slip"u8.ToArray()),
            ("C:/absoluto.txt", "x"u8.ToArray()),
            ("Banda - Musica/instalar.exe", [.. "MZ"u8, 1, 2, 3]),
            ("Banda - Musica/script.ps1", "Remove-Item"u8.ToArray()),
            ("Banda - Musica/disfarcado.ogg", [.. "MZ"u8, 9, 9, 9]),
            ("__MACOSX/Banda - Musica/._song.ini", "lixo"u8.ToArray()),
            ("CON/aux.txt", "nome reservado"u8.ToArray()),
        ]));
        var dest = Path.Combine(tmp.Path, "out");

        var result = ArchiveExtractor.Extract(archive, dest);

        Assert.False(File.Exists(Path.Combine(tmp.Path, "fora.txt")));
        Assert.All(result.Files, f => Assert.StartsWith(dest, f));
        Assert.Contains("instalar.exe", result.SkippedDangerous.Select(Path.GetFileName));
        Assert.Contains("script.ps1", result.SkippedDangerous.Select(Path.GetFileName));
        Assert.Contains("disfarcado.ogg", result.SkippedDangerous.Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(dest, "__MACOSX")));
        Assert.True(File.Exists(Path.Combine(dest, "_CON", "_aux.txt")));
        Assert.True(SongUnitFinder.IsSongFolder(Path.Combine(dest, "Banda - Musica")));
        Assert.Equal(2, result.Warnings.Count);
    }

    [Fact]
    public void Limites_de_quantidade_e_tamanho()
    {
        using var tmp = new TempDir();
        var archive = tmp.File("muitos.zip", Zip(("a.txt", new byte[10]), ("b.txt", new byte[10]), ("c.txt", new byte[10])));

        var many = Assert.Throws<PipelineException>(() =>
            ArchiveExtractor.Extract(archive, Path.Combine(tmp.Path, "o1"), new ExtractionLimits { MaxEntries = 2 }));
        Assert.Equal("ARCHIVE_TOO_MANY_FILES", many.Code);

        var big = Assert.Throws<PipelineException>(() =>
            ArchiveExtractor.Extract(archive, Path.Combine(tmp.Path, "o2"), new ExtractionLimits { MaxTotalBytes = 15 }));
        Assert.Equal("ARCHIVE_TOO_LARGE", big.Code);

        var bomb = tmp.File("bomba.zip", Zip(("zeros.bin", new byte[2_000_000])));
        var ratio = Assert.Throws<PipelineException>(() =>
            ArchiveExtractor.Extract(bomb, Path.Combine(tmp.Path, "o3"), new ExtractionLimits { RatioCheckFloor = 1000 }));
        Assert.Equal("ARCHIVE_BOMB", ratio.Code);
    }

    [Fact]
    public void Arquivo_corrompido_vira_erro_com_codigo()
    {
        using var tmp = new TempDir();
        var bad = tmp.File("ruim.zip", [.. "PK\x03\x04"u8, .. new byte[64]]);
        var ex = Assert.Throws<PipelineException>(() => ArchiveExtractor.Extract(bad, Path.Combine(tmp.Path, "o")));
        Assert.Equal("CORRUPT_ARCHIVE", ex.Code);
    }

    [Fact]
    public void Analisa_compactado_dentro_de_compactado()
    {
        using var tmp = new TempDir();
        var inner = Zip(PcSongEntries("Interna - Musica"));
        var outer = tmp.File("externo.zip", Zip(("pacote/interno.zip", inner), ("leia-me.txt", "oi"u8.ToArray())));

        var result = Analyzer.Analyze(outer, Path.Combine(tmp.Path, "extract"));

        Assert.Equal(AnalysisOutcome.Songs, result.Outcome);
        var unit = Assert.Single(result.Units);
        Assert.Equal(SongKind.Folder, unit.Kind);
        Assert.Equal("ZIP", result.DetectedType);
    }

    [Fact]
    public void Analisa_tipos_soltos()
    {
        using var tmp = new TempDir();
        var con = tmp.File("x_rb3con", Fixtures.Con(Fixtures.PackageFiles(seconds: 0.1)));
        Assert.Equal(SongKind.Con, Assert.Single(Analyzer.Analyze(con, tmp.Sub("e1")).Units).Kind);

        var exe = tmp.File("setup.exe", [.. "MZ"u8, 0, 0]);
        Assert.Equal(AnalysisOutcome.Quarantine, Analyzer.Analyze(exe, tmp.Sub("e2")).Outcome);

        var pirs = tmp.File("x_pirs", [.. "PIRS"u8, .. new byte[0xD000]]);
        Assert.Equal(AnalysisOutcome.Unsupported, Analyzer.Analyze(pirs, tmp.Sub("e3")).Outcome);

        var txt = tmp.File("leia.txt", "nada"u8.ToArray());
        Assert.Equal(AnalysisOutcome.Unsupported, Analyzer.Analyze(txt, tmp.Sub("e4")).Outcome);
    }
}

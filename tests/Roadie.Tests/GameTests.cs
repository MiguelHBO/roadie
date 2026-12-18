using System.Text.Json.Nodes;
using Roadie.Core.Game;

namespace Roadie.Tests;

public class GameTests
{
    private const string Settings = """
        {
          "SongFolders": [
            "D:\\Musicas\\Clone Hero"
          ],
          "VolumeSetting": 0.8,
          "Nested": { "A": 1 }
        }
        """;

    [Fact]
    public void Adiciona_pasta_com_backup_e_preserva_o_resto()
    {
        using var tmp = new TempDir();
        var path = tmp.File("settings.json", System.Text.Encoding.UTF8.GetBytes(Settings));

        var change = YargSettingsFile.AddSongFolder(path, @"C:\Roadie\Biblioteca", () => false);

        Assert.Equal(SongFolderChange.Added, change);
        var folders = YargSettingsFile.ReadSongFolders(path)!;
        Assert.Equal([@"D:\Musicas\Clone Hero", @"C:\Roadie\Biblioteca"], folders);
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(0.8, root["VolumeSetting"]!.GetValue<double>());
        Assert.Equal(1, root["Nested"]!["A"]!.GetValue<int>());
        Assert.Single(Directory.GetFiles(tmp.Path, "settings.json.roadie-bak-*"));

        Assert.Equal(SongFolderChange.AlreadyPresent, YargSettingsFile.AddSongFolder(path, @"c:\roadie\biblioteca\", () => false));
    }

    [Fact]
    public void Recusa_com_jogo_aberto_formato_desconhecido_ou_sem_arquivo()
    {
        using var tmp = new TempDir();
        var path = tmp.File("settings.json", System.Text.Encoding.UTF8.GetBytes(Settings));
        Assert.Equal(SongFolderChange.YargRunning, YargSettingsFile.AddSongFolder(path, @"C:\X", () => true));
        Assert.Equal(Settings, File.ReadAllText(path));

        var weird = tmp.File("weird.json", """{ "Pastas": [] }"""u8.ToArray());
        Assert.Equal(SongFolderChange.UnknownFormat, YargSettingsFile.AddSongFolder(weird, @"C:\X", () => false));

        Assert.Equal(SongFolderChange.SettingsNotFound,
            YargSettingsFile.AddSongFolder(Path.Combine(tmp.Path, "nao.json"), @"C:\X", () => false));
    }

    [Fact]
    public void Le_badsongs_do_yarg()
    {
        var entries = BadSongsFile.Parse("""
            Total Errors: 3

            C:\Lib\RhythmVerse\Banda - Musica (X)\notes.chart
            No audio accompanying the chart file

            C:\Lib\RhythmVerse (CON)\pack_rb3con - song2
            Mogg file uses unsupported encryption

            C:\Lib\Velha
            Loose chart files halted all traversal into the subdirectories at this location.
            To fix, if desired, place the loose chart files in a separate dedicated folder.
            """.Split('\n'));

        Assert.Equal(3, entries.Count);
        Assert.Equal("Sem áudio junto do chart.", entries[0].Summary);
        Assert.Equal(2, entries[2].Reasons.Count);
        Assert.True(BadSongsFile.Matches(entries[0], @"C:\Lib\RhythmVerse\Banda - Musica (X)"));
        Assert.True(BadSongsFile.Matches(entries[1], @"C:\Lib\RhythmVerse (CON)\pack_rb3con"));
        Assert.False(BadSongsFile.Matches(entries[0], @"C:\Lib\RhythmVerse\Banda"));
    }

    [Fact]
    public void Detecta_pastas_de_dados_do_yarg()
    {
        using var tmp = new TempDir();
        tmp.Sub("YARC", "YARG", "nightly");
        tmp.Sub("YARC", "YARG", "release");
        var found = YargPaths.Detect("nightly", tmp.Path);
        Assert.Equal(2, found.Count);
        Assert.EndsWith("nightly", found[0].DataFolder);
        Assert.EndsWith("settings.json", found[0].SettingsFile);
    }

    [Fact]
    public void Lancar_sem_executavel_retorna_erro_em_portugues()
    {
        var result = GameLauncher.Launch(@"C:\nao\existe\YARG.exe", "");
        Assert.False(result.Started);
        Assert.Contains("YARG.exe", result.Error);
    }
}

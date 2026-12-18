using Roadie.Core.Conversion;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;
using Roadie.Core.Settings;

namespace Roadie.Tests;

public class PipelineTests
{
    private static byte[] Con(int moggVersion = 0x0A, params Fixtures.DtaSong[] songs) =>
        Fixtures.Con(Fixtures.PackageFiles(moggVersion, 0.1, songs));

    [Fact]
    public async Task Download_de_con_e_convertido_e_instalado_em_RhythmVerse()
    {
        using var host = new TestHost();
        var job = await host.DownloadAsync("FlowerInAHurricane_rb3con", Con());

        Assert.Equal(JobState.Installed, job.State);
        Assert.Equal("CON (Xbox 360)", job.DetectedType);
        Assert.Equal("roadie-native", job.Engine);
        var result = Assert.Single(job.Results);
        Assert.Equal("installed", result.Action);

        var installed = Path.Combine(host.LibraryRoot, "RhythmVerse", "Artista X - Musica de Teste (Charter Y)");
        Assert.True(File.Exists(Path.Combine(installed, "song.ini")));
        Assert.True(File.Exists(Path.Combine(installed, "guitar.opus")));

        var song = Assert.Single(host.Library.GetAll());
        Assert.Equal(SongKind.Folder, song.Kind);
        Assert.Equal(SongOrigin.RhythmVerse, song.Origin);
        Assert.Equal("https://rhythmverse.co/song/teste", song.OriginUrl);
        Assert.Equal(job.Id, song.JobId);
        Assert.NotNull(song.CoverPath);

        // Original guardado fora da biblioteca (30 dias) e staging limpo.
        Assert.True(host.Originals.TotalBytes() > 0);
        Assert.NotNull(host.Originals.FindForJob(job.Id));
        Assert.False(Directory.Exists(job.StagingPath));
        Assert.Empty(Directory.GetFiles(host.LibraryRoot, "*_rb3con", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Mesma_musica_de_novo_pergunta_e_pode_ser_ignorada()
    {
        using var host = new TestHost();
        await host.DownloadAsync("a_rb3con", Con());

        // A conversão gera bytes diferentes a cada vez (serial do Ogg), então é duplicata "provável".
        var second = await host.DownloadAsync("a_rb3con", Con());
        Assert.Equal(JobState.AwaitingDecision, second.State);
        Assert.Equal(DecisionKind.ProbableDuplicate, second.Decision!.Kind);
        Assert.Contains(second.Decision.Options, o => o.Id == "replace");

        var done = await host.ResolveAsync(second, "skip");
        Assert.Equal(JobState.Skipped, done.State);
        Assert.Single(host.Library.GetAll());
    }

    [Fact]
    public async Task Substituir_manda_a_versao_antiga_para_a_lixeira()
    {
        using var host = new TestHost();
        await host.DownloadAsync("a_rb3con", Con());
        var old = Assert.Single(host.Library.GetAll());

        var second = await host.DownloadAsync("a_rb3con", Con());
        var done = await host.ResolveAsync(second, "replace");

        Assert.Equal(JobState.Installed, done.State);
        Assert.Equal("replaced", Assert.Single(done.Results).Action);
        Assert.Contains(old.Path, host.Trash.Deleted);
        Assert.NotEqual(old.ContentId, Assert.Single(host.Library.GetAll()).ContentId);
    }

    [Fact]
    public async Task Modo_perguntar_e_manter_como_con()
    {
        using var host = new TestHost(configure: s => s.InstallMode = InstallMode.Ask);
        var job = await host.DownloadAsync("Pack_rb3con", Con());
        Assert.Equal(JobState.AwaitingDecision, job.State);
        Assert.Equal(DecisionKind.ChooseMode, job.Decision!.Kind);

        var done = await host.ResolveAsync(job, "keepcon");

        Assert.Equal(JobState.Installed, done.State);
        var con = Path.Combine(host.LibraryRoot, "RhythmVerse (CON)", "Pack_rb3con");
        Assert.True(File.Exists(con));
        var song = Assert.Single(host.Library.GetAll());
        Assert.Equal(SongKind.Con, song.Kind);
        Assert.Null(host.Originals.FindForJob(job.Id)); // o próprio original foi instalado
    }

    [Fact]
    public async Task Executavel_vai_para_a_quarentena()
    {
        using var host = new TestHost();
        var job = await host.DownloadAsync("musica.exe", [.. "MZ"u8, 0, 0, 0]);
        Assert.Equal(JobState.Quarantined, job.State);
        Assert.Single(Directory.GetFiles(host.Paths.Quarantine));
        Assert.Empty(host.Library.GetAll());
    }

    [Fact]
    public async Task Zip_com_executavel_pergunta_e_instala_so_as_musicas()
    {
        using var host = new TestHost();
        var zip = ArchiveTests.Zip([.. ArchiveTests.PcSongEntries("Banda - Musica"), ("Banda - Musica/virus.exe", [.. "MZ"u8, 1])]);

        var job = await host.DownloadAsync("pack.zip", zip);
        Assert.Equal(JobState.AwaitingDecision, job.State);
        Assert.Equal(DecisionKind.Quarantine, job.Decision!.Kind);

        var done = await host.ResolveAsync(job, "install");
        Assert.Equal(JobState.Installed, done.State);
        Assert.Contains("virus.exe", done.DangerousFiles.Select(Path.GetFileName));
        Assert.Empty(Directory.GetFiles(host.LibraryRoot, "*.exe", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Audio_criptografado_falha_com_mensagem_clara()
    {
        using var host = new TestHost();
        var job = await host.DownloadAsync("cripto_rb3con", Con(0x0B));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(ConversionErrors.EncryptedAudio, job.ErrorCode);
        Assert.False(job.CanInstallAsCon);
        Assert.True(Directory.Exists(job.StagingPath)); // mantido para diagnóstico
    }

    [Fact]
    public async Task Importacao_copia_sem_mexer_no_original_e_detecta_duplicata_exata()
    {
        using var host = new TestHost();
        var source = Fixtures.PcSong(Path.Combine(host.Temp.Path, "Minhas", "Banda PC - Musica PC"));

        var job = await host.ImportAsync(source);
        Assert.Equal(JobState.Installed, job.State);
        Assert.True(Directory.Exists(source));
        Assert.True(Directory.Exists(Path.Combine(host.LibraryRoot, "Importadas", "Banda PC - Musica PC (Fulano)")));

        var again = await host.ImportAsync(source);
        Assert.Equal(JobState.AwaitingDecision, again.State);
        Assert.Equal(DecisionKind.Duplicate, again.Decision!.Kind);
        var skipped = await host.ResolveAsync(again, "skip");
        Assert.Equal(JobState.Skipped, skipped.State);
    }

    [Fact]
    public async Task Falha_do_conversor_oferece_instalar_como_con()
    {
        using var host = new TestHost(new BrokenEngine());
        var job = await host.DownloadAsync("x_rb3con", Con());
        Assert.Equal(JobState.Failed, job.State);
        Assert.True(job.CanInstallAsCon);

        host.Pipeline.Retry(job.Id, InstallMode.KeepCon);
        await host.Pipeline.WaitIdleAsync(job.Id);
        var retried = host.Pipeline.Get(job.Id)!;
        Assert.Equal(JobState.Installed, retried.State);
        Assert.True(File.Exists(Path.Combine(host.LibraryRoot, "RhythmVerse (CON)", "x_rb3con")));
    }

    [Fact]
    public async Task Jobs_sao_persistidos_e_retomados()
    {
        using var host = new TestHost(configure: s => s.InstallMode = InstallMode.Ask);
        var job = await host.DownloadAsync("p_rb3con", Con());
        Assert.Equal(JobState.AwaitingDecision, job.State);

        // Um novo pipeline (como após reiniciar o launcher) recarrega o job e a decisão pendente.
        using var reopened = new InstallPipeline(host.Paths, host.Settings, host.Jobs, host.Library, host.Originals, host.Engine, host.Trash);
        var loaded = reopened.Get(job.Id);
        Assert.NotNull(loaded);
        Assert.Equal(JobState.AwaitingDecision, loaded!.State);
        reopened.ResumeInterrupted();
        reopened.Resolve(job.Id, "convert");
        await reopened.WaitIdleAsync(job.Id);
        Assert.Equal(JobState.Installed, reopened.Get(job.Id)!.State);
        Assert.NotEmpty(host.Jobs.Events(job.Id));
    }

    [Fact]
    public async Task Varredura_e_remocao_da_biblioteca()
    {
        using var host = new TestHost();
        Fixtures.PcSong(Path.Combine(host.LibraryRoot, "Antigas", "A"), "Uma");
        Fixtures.ExCon(Path.Combine(host.LibraryRoot, "Antigas", "PackExCon"), Fixtures.PackageFiles(seconds: 0.1));
        File.WriteAllBytes(Path.Combine(host.LibraryRoot, "Antigas", "solto_rb3con"), Con());

        var report = host.Library.Scan([host.LibraryRoot]);
        Assert.Equal(3, report.Found);
        Assert.Equal(3, host.Library.GetAll().Count);
        Assert.Contains(host.Library.GetAll(), s => s.Kind == SongKind.ExCon);

        var folder = host.Library.GetAll().Single(s => s.Kind == SongKind.Folder);
        host.Library.Remove(folder, host.Trash);
        Assert.Contains(folder.Path, host.Trash.Deleted);
        Assert.Equal(2, host.Library.GetAll().Count);

        // Algo apagado por fora some na próxima varredura.
        File.Delete(Path.Combine(host.LibraryRoot, "Antigas", "solto_rb3con"));
        Assert.Equal(1, host.Library.Scan([host.LibraryRoot]).Removed);
    }

    private sealed class BrokenEngine : IConversionEngine
    {
        public string Name => "quebrado";
        public string Version => "0";
        public Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionEvent>? events, CancellationToken ct) =>
            Task.FromResult(ConversionResult.Fail(Name, Version, ConversionErrors.EngineCrash));
    }
}

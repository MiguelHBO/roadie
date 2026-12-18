using Roadie.Converter;
using Roadie.Core;
using Roadie.Core.Conversion;
using Roadie.Core.Data;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;
using Roadie.Core.Settings;

namespace Roadie.Tests;

public sealed class FakeTrash : ITrash
{
    public List<string> Deleted { get; } = [];

    public void Delete(string path)
    {
        Deleted.Add(path);
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else if (File.Exists(path)) File.Delete(path);
    }
}

/// <summary>Monta os serviços reais (SQLite, biblioteca, pipeline) numa pasta temporária.</summary>
public sealed class TestHost : IDisposable
{
    public TestHost(IConversionEngine? engine = null, Action<AppSettings>? configure = null)
    {
        Temp = new TempDir();
        Paths = new AppPaths(Path.Combine(Temp.Path, "app"));
        Paths.EnsureCreated();
        Db = new Database(Paths.Database);
        Db.Migrate();
        Settings = new SettingsStore(Db);
        LibraryRoot = Temp.Sub("Biblioteca");
        Settings.Update(s =>
        {
            s.LibraryRoot = LibraryRoot;
            s.InstallMode = InstallMode.Convert;
            s.OriginalsPolicy = OriginalsPolicy.Keep30Days;
            configure?.Invoke(s);
        });
        Songs = new SongStore(Db);
        Jobs = new JobStore(Db);
        Originals = new OriginalsStore(Db);
        Library = new LibraryService(Songs, new ContentHasher(new HashCacheStore(Db)), Paths);
        Trash = new FakeTrash();
        Engine = engine ?? new NativeConversionEngine(_ => new SyntheticPcm(6, 0.3, c => c != 5));
        Pipeline = new InstallPipeline(Paths, Settings, Jobs, Library, Originals, Engine, Trash);
    }

    public TempDir Temp { get; }
    public AppPaths Paths { get; }
    public Database Db { get; }
    public SettingsStore Settings { get; }
    public string LibraryRoot { get; }
    public SongStore Songs { get; }
    public JobStore Jobs { get; }
    public OriginalsStore Originals { get; }
    public LibraryService Library { get; }
    public FakeTrash Trash { get; }
    public IConversionEngine Engine { get; }
    public InstallPipeline Pipeline { get; }

    /// <summary>Simula um download da Loja: cria o job, grava o arquivo e conclui.</summary>
    public async Task<InstallJob> DownloadAsync(string fileName, byte[] content, string? pageUrl = "https://rhythmverse.co/song/teste")
    {
        var job = Pipeline.BeginDownload(JobSource.Store, fileName, sourceUrl: "https://exemplo/arquivo", pageUrl: pageUrl);
        await File.WriteAllBytesAsync(job.DownloadPath, content);
        Pipeline.CompleteDownload(job.Id);
        await Pipeline.WaitIdleAsync(job.Id, TimeSpan.FromMinutes(2));
        return Pipeline.Get(job.Id)!;
    }

    public async Task<InstallJob> ImportAsync(string path)
    {
        var job = Pipeline.Import(path);
        await Pipeline.WaitIdleAsync(job.Id, TimeSpan.FromMinutes(2));
        return Pipeline.Get(job.Id)!;
    }

    public async Task<InstallJob> ResolveAsync(InstallJob job, string option)
    {
        Pipeline.Resolve(job.Id, option);
        await Pipeline.WaitIdleAsync(job.Id, TimeSpan.FromMinutes(2));
        return Pipeline.Get(job.Id)!;
    }

    public void Dispose()
    {
        Pipeline.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Temp.Dispose();
    }
}

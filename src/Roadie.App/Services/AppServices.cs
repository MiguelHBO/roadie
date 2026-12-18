using System.Reflection;
using Roadie.Core;
using Roadie.Core.Conversion;
using Roadie.Core.Data;
using Roadie.Core.Game;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;
using Roadie.Core.Settings;
using Roadie.Sync;

namespace Roadie.App.Services;

/// <summary>Raiz de composição: cria e guarda os serviços reais do Core e do Sync.</summary>
public sealed class AppServices : IAsyncDisposable
{
    private AppServices(AppPaths paths, Database db)
    {
        Paths = paths;
        Db = db;
        Settings = new SettingsStore(db);
        if (Settings.Current.OriginalsFolder is { Length: > 0 } originals) paths.Originals = originals;
        Directory.CreateDirectory(paths.Originals);

        HashCache = new HashCacheStore(db);
        Jobs = new JobStore(db);
        Library = new LibraryService(new SongStore(db), new ContentHasher(HashCache), paths);
        Trash = new RecycleBinTrash();
        Engine = new SidecarConversionEngine(SidecarConversionEngine.DefaultHostPath);
        Pipeline = new InstallPipeline(paths, Settings, Jobs, Library, new OriginalsStore(db), Engine, Trash);

        Sharing = new SharingStore(db);
        Peers = new PeerStore(db);
        Inventory = new InventoryBuilder(Library, Sharing, Settings);
        Server = new PeerServer(Inventory, Settings, Peers, Version);
        Client = new PeerClient();
        Room = new RoomService(Settings, Peers, Sharing, Inventory, Library, Pipeline, Server, Client);
    }

    public static string Version { get; } = ReadVersion();

    public AppPaths Paths { get; }
    public Database Db { get; }
    public SettingsStore Settings { get; }
    public HashCacheStore HashCache { get; }
    public JobStore Jobs { get; }
    public LibraryService Library { get; }
    public ITrash Trash { get; }
    public IConversionEngine Engine { get; }
    public InstallPipeline Pipeline { get; }
    public SharingStore Sharing { get; }
    public PeerStore Peers { get; }
    public InventoryBuilder Inventory { get; }
    public PeerServer Server { get; }
    public PeerClient Client { get; }
    public RoomService Room { get; }

    public bool ConverterAvailable => File.Exists(SidecarConversionEngine.DefaultHostPath);

    public static AppServices Create(AppPaths paths)
    {
        paths.EnsureCreated();
        var db = new Database(paths.Database);
        db.Migrate();
        return new AppServices(paths, db);
    }

    /// <summary>Biblioteca gerenciada + pastas externas que existem.</summary>
    public List<string> LibraryRoots()
    {
        var s = Settings.Current;
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.LibraryRoot)) roots.Add(s.LibraryRoot);
        roots.AddRange(s.ExternalRoots.Where(r => !string.IsNullOrWhiteSpace(r)));
        return roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Pasta de dados do YARG do canal configurado (ou do primeiro encontrado).</summary>
    public YargPaths? YargData => YargPaths.Detect(Settings.Current.YargChannel).FirstOrDefault();

    /// <summary>Lê o badsongs.txt do YARG e marca as músicas rejeitadas. Devolve quantas foram marcadas.</summary>
    public int ApplyBadSongs()
    {
        if (YargData is not { } yarg || !File.Exists(yarg.BadSongs)) return 0;
        try
        {
            return Library.ApplyBadSongs(BadSongsFile.Read(yarg.BadSongs));
        }
        catch (IOException ex)
        {
            Serilog.Log.Warning(ex, "Não foi possível ler {Path}", yarg.BadSongs);
            return 0;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Pipeline.Dispose();
        await Room.DisposeAsync();
        Client.Dispose();
    }

    private static string ReadVersion()
    {
        var info = typeof(AppServices).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = info.IndexOf('+');
        return plus > 0 ? info[..plus] : info;
    }
}

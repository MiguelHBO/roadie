using System.Text.Json;
using System.Text.Json.Serialization;
using Roadie.Core.Data;

namespace Roadie.Core.Settings;

public enum InstallMode { Convert, KeepCon, Ask }

public enum AudioMode { Stems, Stereo }

public enum OriginalsPolicy { Keep, Keep30Days, Discard }

/// <summary>Preferências do usuário (seção 18.3-J da especificação).</summary>
public sealed class AppSettings
{
    // Geral
    public bool FirstRunCompleted { get; set; }
    public bool MinimizeToTrayOnPlay { get; set; }
    /// <summary>Dark (padrão), Light ou System.</summary>
    public string Theme { get; set; } = "Dark";

    // Biblioteca
    public string? LibraryRoot { get; set; }
    public List<string> ExternalRoots { get; set; } = new();

    // Jogo
    public string? YargExePath { get; set; }
    public string YargArguments { get; set; } = string.Empty;
    public string YargChannel { get; set; } = "release";
    public DateTime? LastGameLaunch { get; set; }

    // Loja
    public string StoreHomeUrl { get; set; } = "https://rhythmverse.co/songfiles/game/rb3xbox";
    public bool WatchFolderEnabled { get; set; }
    public string? WatchFolder { get; set; }

    // Conversão
    public InstallMode InstallMode { get; set; } = InstallMode.Convert;
    public AudioMode AudioMode { get; set; } = AudioMode.Stems;
    public int AudioQuality { get; set; } = 5;
    public bool WriteHopoThreshold { get; set; }
    public bool UseSubgenre { get; set; }
    public int MaxParallelConversions { get; set; } = 2;
    public OriginalsPolicy OriginalsPolicy { get; set; } = OriginalsPolicy.Keep30Days;
    public string? OriginalsFolder { get; set; }

    // Sala / Sync
    public string Nickname { get; set; } = Environment.UserName;
    public string PeerId { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public int SyncPort { get; set; } = 47831;
    public string? SyncBindAddress { get; set; }
    public string? RoomId { get; set; }
    public string? RoomSecret { get; set; }
    public bool SyncEnabled { get; set; }
    public bool DontAskAboutExclusives { get; set; }
    public bool AnnounceOriginUrl { get; set; } = true;
    public bool IncludeExternalRootsInSync { get; set; }
}

/// <summary>Guarda as configurações no SQLite como um único documento JSON.</summary>
public sealed class SettingsStore
{
    private const string Key = "app";
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Database _db;
    private readonly object _gate = new();
    private AppSettings? _cached;

    public SettingsStore(Database db) => _db = db;

    public event Action<AppSettings>? Changed;

    public AppSettings Current
    {
        get
        {
            lock (_gate)
            {
                if (_cached is not null) return _cached;
                var json = _db.Scalar<string>("SELECT value FROM settings WHERE key = $k", ("$k", Key));
                _cached = json is null ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(json, Json) ?? new AppSettings();
                return _cached;
            }
        }
    }

    public void Update(Action<AppSettings> change)
    {
        AppSettings snapshot;
        lock (_gate)
        {
            var settings = Current;
            change(settings);
            var json = JsonSerializer.Serialize(settings, Json);
            _db.Execute(
                "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                ("$k", Key), ("$v", json));
            snapshot = settings;
        }
        Changed?.Invoke(snapshot);
    }
}

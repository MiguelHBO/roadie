using System.Text.Json;
using System.Text.Json.Serialization;
using Roadie.Core.Library;

namespace Roadie.Sync;

/// <summary>Mensagens do protocolo "roadie-sync/1" (seção 24). JSON em snake_case.</summary>
public static class SyncProtocol
{
    public const string Version = "roadie-sync/1";
    public const string RoomHeader = "X-Roadie-Room";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static string KindName(SongKind kind) => kind switch
    {
        SongKind.Folder => "folder",
        SongKind.Sng => "sng",
        SongKind.Con => "con",
        SongKind.ExCon => "excon",
        _ => "unknown",
    };

    public static SongKind? ParseKind(string? kind) => kind switch
    {
        "folder" => SongKind.Folder,
        "sng" => SongKind.Sng,
        "con" => SongKind.Con,
        "excon" => SongKind.ExCon,
        _ => null,
    };
}

public sealed record PeerIdentity(string Id, string Name);

public sealed record HealthResponse(string Protocol, string Status);

public sealed record PeerInfoResponse(string Protocol, PeerIdentity Peer, string AppVersion, int SongCount, int SharedCount);

public sealed record HelloRequest(string Id, string Name, int Port);

public sealed record InventorySong(string? Title, string? Artist, string? Charter);

public sealed record InventoryItem
{
    public required string ContentId { get; init; }
    public required string Kind { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? Charter { get; init; }
    public string? LogicalKey { get; init; }
    public long TotalBytes { get; init; }
    public int SongCount { get; init; } = 1;
    public List<InventorySong>? Songs { get; init; }
    public string? OriginUrl { get; init; }

    public string DisplayTitle => SongCount > 1 ? $"Pack ({SongCount} músicas)" : Title ?? "Sem nome";
}

/// <summary>
/// Inventário de um peer. <see cref="Items"/> traz só as músicas autorizadas (com metadados);
/// <see cref="Have"/> traz os content_id de tudo o que o peer tem — hashes opacos, sem títulos —
/// para que os outros saibam o que é exclusivo sem que músicas privadas sejam reveladas.
/// </summary>
public sealed record InventoryManifest
{
    public string Protocol { get; init; } = SyncProtocol.Version;
    public required PeerIdentity Peer { get; init; }
    public DateTime GeneratedAt { get; init; } = DateTime.UtcNow;
    public List<InventoryItem> Items { get; init; } = [];
    public List<string> Have { get; init; } = [];
}

public sealed record ManifestFile(string FileId, string Path, long Size, string Hash);

public sealed record SongManifest
{
    public required string ContentId { get; init; }
    public required string Kind { get; init; }
    /// <summary>Nome sugerido para a pasta/arquivo (sem caminho).</summary>
    public required string Name { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public List<ManifestFile> Files { get; init; } = [];
}

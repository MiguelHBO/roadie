using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Roadie.Core.Data;
using Roadie.Core.Settings;

namespace Roadie.Sync;

/// <summary>
/// Serviço local do peer (seção 24). Só anuncia e entrega músicas autorizadas; nunca aceita caminhos do cliente.
/// Toda rota, menos /health, exige o segredo da sala (Bearer) e o id da sala no cabeçalho X-Roadie-Room.
/// </summary>
public sealed class PeerServer : IAsyncDisposable
{
    private readonly InventoryBuilder _inventory;
    private readonly SettingsStore _settings;
    private readonly PeerStore _peers;
    private readonly string _appVersion;
    private WebApplication? _app;

    public PeerServer(InventoryBuilder inventory, SettingsStore settings, PeerStore peers, string appVersion)
    {
        _inventory = inventory;
        _settings = settings;
        _peers = peers;
        _appVersion = appVersion;
    }

    public bool IsRunning => _app is not null;
    public string? ListenUrl { get; private set; }

    /// <summary>Um participante se apresentou (POST /hello) e foi salvo na lista de peers.</summary>
    public event Action<PeerRecord>? PeerAnnounced;

    /// <summary>Um arquivo foi entregue a um peer (para exibir na interface).</summary>
    public event Action<string, string>? FileServed;

    public PeerIdentity Identity => new(_settings.Current.PeerId, _settings.Current.Nickname);

    public async Task StartAsync(IPAddress address, int port, CancellationToken ct = default)
    {
        if (_app is not null) return;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(address, port);
            options.Limits.MaxConcurrentConnections = 32;
            options.Limits.MaxRequestBodySize = 64 * 1024;
            options.AddServerHeader = false;
        });

        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api/v1/health") || Authorized(context.Request))
            {
                await next(context);
                return;
            }
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        });

        var api = app.MapGroup("/api/v1");
        api.MapGet("/health", () => Results.Json(new HealthResponse(SyncProtocol.Version, "ok"), SyncProtocol.Json));

        api.MapGet("/peer", () =>
        {
            var manifest = _inventory.BuildManifest(Identity);
            return Results.Json(new PeerInfoResponse(SyncProtocol.Version, Identity, _appVersion, manifest.Have.Count, manifest.Items.Count), SyncProtocol.Json);
        });

        api.MapPost("/hello", async (HttpContext context) =>
        {
            HelloRequest? hello;
            try { hello = await context.Request.ReadFromJsonAsync<HelloRequest>(SyncProtocol.Json, context.RequestAborted); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
            var remote = context.Connection.RemoteIpAddress;
            if (hello is null || remote is null || hello.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(hello.Id)
                || hello.Id == _settings.Current.PeerId || hello.Id.Length > 64)
                return Results.BadRequest();
            var record = new PeerRecord
            {
                Id = hello.Id,
                DisplayName = Clip(hello.Name, 40),
                Address = (remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote).ToString(),
                Port = hello.Port,
                LastSeenAt = DateTime.UtcNow,
                Status = "online",
            };
            _peers.Save(record);
            PeerAnnounced?.Invoke(record);
            return Results.Json(Identity, SyncProtocol.Json);
        });

        api.MapGet("/library/manifest", () => Results.Json(_inventory.BuildManifest(Identity), SyncProtocol.Json));

        api.MapGet("/songs/{contentId}", (string contentId) =>
            _inventory.BuildSongManifest(contentId) is { } manifest
                ? Results.Json(manifest, SyncProtocol.Json)
                : Results.NotFound());

        api.MapGet("/songs/{contentId}/files/{fileId}", (string contentId, string fileId, HttpContext context) =>
        {
            if (_inventory.ResolveFile(contentId, fileId) is not { } file) return Results.NotFound();
            FileServed?.Invoke(contentId, context.Connection.RemoteIpAddress?.ToString() ?? "?");
            return Results.File(file.Path, "application/octet-stream", enableRangeProcessing: true);
        });

        await app.StartAsync(ct);
        _app = app;
        ListenUrl = $"http://{address}:{port}";
        Serilog.Log.Information("Serviço de Sync ouvindo em {Url}", ListenUrl);
    }

    public async Task StopAsync()
    {
        if (_app is null) return;
        var app = _app;
        _app = null;
        ListenUrl = null;
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private bool Authorized(HttpRequest request)
    {
        var settings = _settings.Current;
        if (string.IsNullOrEmpty(settings.RoomSecret) || string.IsNullOrEmpty(settings.RoomId)) return false;
        if (!string.Equals(request.Headers[SyncProtocol.RoomHeader].ToString(), settings.RoomId, StringComparison.Ordinal)) return false;
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        return SecretsEqual(header["Bearer ".Length..], settings.RoomSecret);
    }

    /// <summary>Comparação em tempo constante (compara os hashes, que têm sempre o mesmo tamanho).</summary>
    public static bool SecretsEqual(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private static string Clip(string? text, int max)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) t = "Amigo";
        return t.Length <= max ? t : t[..max];
    }
}

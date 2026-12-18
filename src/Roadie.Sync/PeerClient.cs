using System.Net.Http.Headers;
using System.Net.Http.Json;
using Roadie.Core.Data;
using Roadie.Core.Formats;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;

namespace Roadie.Sync;

public sealed record RoomCredentials(string RoomId, string Secret);

public sealed class SyncException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Cliente do protocolo. Ao baixar, valida cada caminho, tamanho e hash, e confere que o conjunto
/// recebido resulta no mesmo content_id pedido antes de entregar a música ao pipeline (seção 17.4).
/// </summary>
public sealed class PeerClient : IDisposable
{
    public const long MaxSongBytes = 8L * 1024 * 1024 * 1024;
    public const int MaxFiles = 2_000;

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public PeerClient(HttpClient? http = null)
    {
        _ownsHttp = http is null;
        _http = http ?? new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.None,
        })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static Uri BaseUri(PeerRecord peer) => new($"http://{FormatHost(peer.Address)}:{peer.Port}/api/v1/");

    private static string FormatHost(string address) =>
        System.Net.IPAddress.TryParse(address, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{address}]" : address;

    private HttpRequestMessage Request(HttpMethod method, PeerRecord peer, string relative, RoomCredentials? room)
    {
        var message = new HttpRequestMessage(method, new Uri(BaseUri(peer), relative));
        if (room is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", room.Secret);
            message.Headers.Add(SyncProtocol.RoomHeader, room.RoomId);
        }
        return message;
    }

    private async Task<T> GetJsonAsync<T>(PeerRecord peer, string relative, RoomCredentials? room, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var request = Request(HttpMethod.Get, peer, relative, room);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token, ct);
        return await response.Content.ReadFromJsonAsync<T>(SyncProtocol.Json, cts.Token)
               ?? throw new SyncException("Resposta vazia do participante.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption option, CancellationToken token, CancellationToken userToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, option, token);
        }
        catch (OperationCanceledException) when (!userToken.IsCancellationRequested)
        {
            throw new SyncException("O participante não respondeu a tempo.");
        }
        catch (HttpRequestException ex)
        {
            throw new SyncException("Não foi possível conectar ao participante: " + ex.Message, ex);
        }
        if (response.IsSuccessStatusCode) return response;
        var status = response.StatusCode;
        response.Dispose();
        throw new SyncException(status switch
        {
            System.Net.HttpStatusCode.Unauthorized => "O participante recusou o acesso: a sala ou o segredo não conferem.",
            System.Net.HttpStatusCode.NotFound => "A música não está mais disponível neste participante.",
            _ => $"O participante respondeu com erro {(int)status}.",
        });
    }

    public Task<HealthResponse> HealthAsync(PeerRecord peer, CancellationToken ct = default) =>
        GetJsonAsync<HealthResponse>(peer, "health", null, TimeSpan.FromSeconds(5), ct);

    public Task<PeerInfoResponse> PeerInfoAsync(PeerRecord peer, RoomCredentials room, CancellationToken ct = default) =>
        GetJsonAsync<PeerInfoResponse>(peer, "peer", room, TimeSpan.FromSeconds(10), ct);

    public async Task<InventoryManifest> ManifestAsync(PeerRecord peer, RoomCredentials room, CancellationToken ct = default)
    {
        var manifest = await GetJsonAsync<InventoryManifest>(peer, "library/manifest", room, TimeSpan.FromSeconds(30), ct);
        if (manifest.Protocol != SyncProtocol.Version)
            throw new SyncException($"Versão de protocolo incompatível ({manifest.Protocol}). Atualizem o Roadie.");
        return manifest;
    }

    public Task<SongManifest> SongAsync(PeerRecord peer, RoomCredentials room, string contentId, CancellationToken ct = default) =>
        GetJsonAsync<SongManifest>(peer, "songs/" + Uri.EscapeDataString(contentId), room, TimeSpan.FromSeconds(15), ct);

    public async Task<PeerIdentity?> HelloAsync(PeerRecord peer, RoomCredentials room, HelloRequest hello, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));
        using var request = Request(HttpMethod.Post, peer, "hello", room);
        request.Content = JsonContent.Create(hello, options: SyncProtocol.Json);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token, ct);
        return await response.Content.ReadFromJsonAsync<PeerIdentity>(SyncProtocol.Json, cts.Token);
    }

    /// <summary>
    /// Baixa a música para <paramref name="target"/>: o próprio arquivo (.sng/CON) ou uma pasta (pasta de PC; ex-CON fica em target\songs).
    /// </summary>
    public async Task<SongManifest> DownloadSongAsync(PeerRecord peer, RoomCredentials room, string contentId, string target,
        IProgress<(long Done, long Total)>? progress = null, CancellationToken ct = default)
    {
        var manifest = await SongAsync(peer, room, contentId, ct);
        await DownloadSongAsync(peer, room, manifest, contentId, target, progress, ct);
        return manifest;
    }

    /// <summary>Igual ao anterior, com o manifesto já obtido (para saber o nome antes de criar o job).</summary>
    public async Task DownloadSongAsync(PeerRecord peer, RoomCredentials room, SongManifest manifest, string contentId, string target,
        IProgress<(long Done, long Total)>? progress = null, CancellationToken ct = default)
    {
        var kind = Validate(manifest, contentId);
        long total = manifest.Files.Sum(f => f.Size);
        long done = 0;

        bool singleFile = kind is SongKind.Con or SongKind.Sng;
        var root = kind == SongKind.ExCon ? Path.Combine(target, "songs") : target;
        try
        {
            foreach (var file in manifest.Files)
            {
                ct.ThrowIfCancellationRequested();
                var destination = singleFile ? target : Path.Combine(root, ArchiveExtractor.SafeRelativePath(file.Path)!);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                long before = done;
                await DownloadFileAsync(peer, room, contentId, file, destination,
                    n => progress?.Report((before + n, total)), ct);
                done += file.Size;
                progress?.Report((done, total));
            }

            // O conjunto recebido precisa reproduzir exatamente o content_id pedido.
            var received = ContentHasher.ComputeContentId(kind, manifest.Files.Select(f => (f.Path, f.Size, f.Hash)));
            if (received != contentId) throw new SyncException("O conteúdo recebido não confere com a música pedida.");
        }
        catch
        {
            LibraryInstaller.TryDelete(target);
            throw;
        }
    }

    private async Task DownloadFileAsync(PeerRecord peer, RoomCredentials room, string contentId, ManifestFile file,
        string destination, Action<long> onBytes, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, peer,
            $"songs/{Uri.EscapeDataString(contentId)}/files/{Uri.EscapeDataString(file.FileId)}", room);
        using var response = await SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct, ct);
        if (response.Content.Headers.ContentLength is { } length && length != file.Size)
            throw new SyncException($"Tamanho inesperado em \"{file.Path}\".");

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var hasher = Blake3.Hasher.New();
        var temp = destination + ".parcial";
        long written = 0;
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(60));
                    int n;
                    try { n = await input.ReadAsync(buffer, idle.Token); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new SyncException("A transferência parou de responder.");
                    }
                    if (n == 0) break;
                    written += n;
                    if (written > file.Size) throw new SyncException($"\"{file.Path}\" veio maior que o anunciado.");
                    hasher.Update(buffer.AsSpan(0, n));
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    onBytes(written);
                }
            }
            if (written != file.Size) throw new SyncException($"\"{file.Path}\" veio incompleto.");
            if (!string.Equals(hasher.Finalize().ToString(), file.Hash, StringComparison.OrdinalIgnoreCase))
                throw new SyncException($"\"{file.Path}\" chegou corrompido (hash diferente).");
            Roadie.Core.IO.RetryingFileOps.MoveFile(temp, destination);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* melhor esforço */ }
            throw;
        }
    }

    /// <summary>Recusa manifestos com caminhos inseguros, executáveis, tamanhos absurdos ou tipo desconhecido.</summary>
    public static SongKind Validate(SongManifest manifest, string expectedContentId)
    {
        if (manifest.ContentId != expectedContentId) throw new SyncException("O participante enviou o manifesto de outra música.");
        var kind = SyncProtocol.ParseKind(manifest.Kind) ?? throw new SyncException($"Tipo de música desconhecido: {manifest.Kind}.");
        if (manifest.Files.Count == 0 || manifest.Files.Count > MaxFiles) throw new SyncException("Manifesto com quantidade de arquivos inválida.");
        if (manifest.Files.Any(f => f.Size < 0) || manifest.Files.Sum(f => f.Size) > MaxSongBytes)
            throw new SyncException("Manifesto com tamanho inválido.");
        if (manifest.Files.Select(f => f.FileId).Distinct().Count() != manifest.Files.Count)
            throw new SyncException("Manifesto com arquivos repetidos.");

        if (kind is SongKind.Con or SongKind.Sng)
        {
            if (manifest.Files.Count != 1) throw new SyncException("Pacote com mais de um arquivo.");
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in manifest.Files)
            {
                var safe = ArchiveExtractor.SafeRelativePath(file.Path);
                if (safe is null || safe.Replace('\\', '/') != file.Path.Trim('/'))
                    throw new SyncException($"Caminho inseguro no manifesto: {file.Path}");
                if (!seen.Add(safe)) throw new SyncException($"Caminho repetido no manifesto: {file.Path}");
            }
        }
        if (manifest.Files.Any(f => FileSignature.IsDangerousName(f.Path)))
            throw new SyncException("A música contém executáveis ou scripts e foi recusada.");
        return kind;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

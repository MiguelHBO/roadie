using System.Net;
using System.Net.Sockets;
using Roadie.Core.Data;
using Roadie.Core.Library;
using Roadie.Core.Pipeline;
using Roadie.Sync;

namespace Roadie.Tests;

public class SyncTests
{
    [Fact]
    public void Permissoes_por_musica_e_revogacao()
    {
        using var host = new TestHost();
        var sharing = new SharingStore(host.Db);
        Assert.Equal(PermissionStatus.NotEvaluated, sharing.Get("b3:a"));

        sharing.Authorize(["b3:a", "b3:b"]);
        sharing.Deny(["b3:a", "b3:c"]);

        Assert.Equal(PermissionStatus.Revoked, sharing.Get("b3:a"));
        Assert.Equal(PermissionStatus.Authorized, sharing.Get("b3:b"));
        Assert.Equal(PermissionStatus.Denied, sharing.Get("b3:c"));
    }

    private static SongRecord Song(string id, string title, string? key = null) => new()
    {
        ContentId = id, Path = @"C:\Lib\" + title, Title = title, Artist = "A", LogicalKey = key ?? "a|" + title.ToLowerInvariant() + "|x",
        IsValid = true, SongCount = 1,
    };

    [Fact]
    public void Comparacao_da_sala()
    {
        var mine = new List<SongRecord> { Song("b3:1", "Exclusiva"), Song("b3:2", "Comum"), Song("b3:3", "Outra versao", "a|igual|x") };
        var ana = new PeerRecord { Id = "ana", DisplayName = "Ana", Address = "26.0.0.2", Port = 1 };
        var bia = new PeerRecord { Id = "bia", DisplayName = "Bia", Address = "26.0.0.3", Port = 1 };
        var manifest = new InventoryManifest
        {
            Peer = new PeerIdentity("ana", "Ana"),
            Have = ["b3:2", "b3:9", "b3:8"],
            Items =
            [
                new InventoryItem { ContentId = "b3:9", Kind = "folder", Title = "Igual", LogicalKey = "a|igual|x" },
                new InventoryItem { ContentId = "b3:8", Kind = "con", Title = "Nova" },
            ],
        };
        var permissions = new Dictionary<string, PermissionStatus> { ["b3:1"] = PermissionStatus.Authorized };

        var result = RoomComparer.Compare(mine, mine, permissions,
            [new PeerInventory(ana, manifest, null), new PeerInventory(bia, null, "offline")]);

        Assert.False(result.Complete);
        Assert.Equal(2, result.Exclusive.Count);
        Assert.Equal(1, result.PendingDecisions);
        Assert.Equal(["Ana"], result.Exclusive.Single(e => e.Song.ContentId == "b3:3").ProbableMatchPeers);
        Assert.Equal(2, result.Missing.Count);
        Assert.Equal("b3:3", result.Missing.Single(m => m.Item.ContentId == "b3:9").LocalProbableMatch!.ContentId);
        Assert.Equal(1, result.SharedWithSomeone);
        Assert.Contains("parcial", result.Summary);
        // Ana tem 3 músicas (Have) e disponibiliza 2 (Items); Bia está offline e não tem contagem.
        Assert.Equal((3, 2), result.PeerCounts["ana"]);
        Assert.False(result.PeerCounts.ContainsKey("bia"));
    }

    [Theory]
    [InlineData("../fora.ini")]
    [InlineData("C:/Windows/x.ini")]
    [InlineData("pasta/../../x.ini")]
    [InlineData("virus.exe")]
    public void Manifesto_com_caminho_inseguro_e_recusado(string path)
    {
        var manifest = new SongManifest
        {
            ContentId = "b3:x", Kind = "folder", Name = "Musica",
            Files = [new ManifestFile("0", "song.ini", 10, "h"), new ManifestFile("1", path, 10, "h")],
        };
        Assert.Throws<SyncException>(() => PeerClient.Validate(manifest, "b3:x"));
    }

    [Fact]
    public void Convite_ida_e_volta()
    {
        var invite = new RoomInvite(1, "sala1", "segredo", "26.1.2.3", 47831, "Ana", "peer-ana");
        var decoded = RoomInvite.TryDecode(invite.Encode());
        Assert.Equal(invite, decoded);
        Assert.Null(RoomInvite.TryDecode("ROADIE-lixo"));
        Assert.Null(RoomInvite.TryDecode("qualquer coisa"));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task Peer_serve_so_musicas_autorizadas_e_o_cliente_valida_tudo()
    {
        using var ana = new TestHost(configure: s => { s.RoomId = "sala"; s.RoomSecret = "segredo-forte"; s.Nickname = "Ana"; });
        var shared = Fixtures.PcSong(Path.Combine(ana.LibraryRoot, "Importadas", "Compartilhada"), "Compartilhada");
        var priv = Fixtures.PcSong(Path.Combine(ana.LibraryRoot, "Importadas", "Privada"), "Privada");
        ana.Library.Scan([ana.LibraryRoot]);
        var sharedId = ana.Library.GetAll().Single(s => s.Title == "Compartilhada").ContentId;
        var privateId = ana.Library.GetAll().Single(s => s.Title == "Privada").ContentId;

        var sharing = new SharingStore(ana.Db);
        sharing.Authorize([sharedId]);
        var inventory = new InventoryBuilder(ana.Library, sharing, ana.Settings);
        var peers = new PeerStore(ana.Db);
        await using var server = new PeerServer(inventory, ana.Settings, peers, "test");
        int port = FreePort();
        await server.StartAsync(IPAddress.Loopback, port);

        var peer = new PeerRecord { Id = "ana", DisplayName = "Ana", Address = "127.0.0.1", Port = port };
        var room = new RoomCredentials("sala", "segredo-forte");
        using var client = new PeerClient();

        Assert.Equal(SyncProtocol.Version, (await client.HealthAsync(peer)).Protocol);

        var manifest = await client.ManifestAsync(peer, room);
        var item = Assert.Single(manifest.Items);
        Assert.Equal(sharedId, item.ContentId);
        Assert.Contains(privateId, manifest.Have); // só o hash, sem título
        Assert.DoesNotContain(manifest.Items, i => i.Title == "Privada");

        var denied = await Assert.ThrowsAsync<SyncException>(() => client.ManifestAsync(peer, room with { Secret = "errado" }));
        Assert.Contains("recusou", denied.Message);
        await Assert.ThrowsAsync<SyncException>(() => client.SongAsync(peer, room, privateId));

        using var dest = new TempDir();
        var target = Path.Combine(dest.Path, "Compartilhada");
        var song = await client.DownloadSongAsync(peer, room, sharedId, target);
        Assert.Equal("folder", song.Kind);
        Assert.True(File.Exists(Path.Combine(target, "song.ini")));
        var hasher = new ContentHasher(new MemoryHashCache());
        Assert.Equal(sharedId, hasher.HashUnit(target, SongKind.Folder).ContentId);

        // Apresentação: o servidor registra quem chegou.
        await client.HelloAsync(peer, room, new HelloRequest("bia", "Bia", 47999));
        Assert.Contains(peers.GetAll(), p => p.Id == "bia" && p.Port == 47999 && p.Address == "127.0.0.1");
    }

    [Fact]
    public async Task Musica_recebida_de_amigo_entra_pelo_pipeline_em_Amigos()
    {
        using var ana = new TestHost(configure: s => { s.RoomId = "sala"; s.RoomSecret = "s3"; s.Nickname = "Ana"; s.PeerId = "ana"; });
        Fixtures.PcSong(Path.Combine(ana.LibraryRoot, "Importadas", "Musica da Ana"), "Da Ana", "Banda A");
        File.WriteAllBytes(Path.Combine(ana.LibraryRoot, "Importadas", "pack_rb3con"), Fixtures.Con(Fixtures.PackageFiles(seconds: 0.1)));
        ana.Library.Scan([ana.LibraryRoot]);
        var anaSharing = new SharingStore(ana.Db);
        anaSharing.Authorize(ana.Library.GetAll().Select(s => s.ContentId));
        await using var server = new PeerServer(new InventoryBuilder(ana.Library, anaSharing, ana.Settings), ana.Settings, new PeerStore(ana.Db), "t");
        int port = FreePort();
        await server.StartAsync(IPAddress.Loopback, port);

        using var bia = new TestHost(configure: s => { s.RoomId = "sala"; s.RoomSecret = "s3"; s.Nickname = "Bia"; s.PeerId = "bia"; });
        var biaPeers = new PeerStore(bia.Db);
        biaPeers.Save(new PeerRecord { Id = "ana", DisplayName = "Ana", Address = "127.0.0.1", Port = port });
        var biaSharing = new SharingStore(bia.Db);
        var biaInventory = new InventoryBuilder(bia.Library, biaSharing, bia.Settings);
        using var client = new PeerClient();
        await using var biaServer = new PeerServer(biaInventory, bia.Settings, biaPeers, "t");
        await using var room = new RoomService(bia.Settings, biaPeers, biaSharing, biaInventory, bia.Library, bia.Pipeline, biaServer, client);

        var comparison = await room.RefreshAsync();
        Assert.True(comparison.Complete);
        Assert.Equal(2, comparison.Missing.Count);

        foreach (var missing in comparison.Missing)
        {
            var job = await room.DownloadAsync(missing);
            Assert.NotNull(job);
            await bia.Pipeline.WaitIdleAsync(job!.Id);
            var finished = bia.Pipeline.Get(job.Id)!;
            Assert.Equal(JobState.Installed, finished.State);
            Assert.Equal(JobSource.Peer, finished.Source);
        }

        var received = bia.Library.GetAll();
        Assert.Equal(2, received.Count);
        Assert.All(received, s => Assert.Contains(Path.Combine(bia.LibraryRoot, "Amigos"), s.Path));
        Assert.All(received, s => Assert.Equal(SongOrigin.Peer, s.Origin));
        // Mesmo conteúdo dos dois lados: o CON não é convertido no recebimento.
        Assert.Equal(ana.Library.GetAll().Select(s => s.ContentId).Order(), received.Select(s => s.ContentId).Order());

        var after = await room.RefreshAsync();
        Assert.Empty(after.Missing);
    }
}

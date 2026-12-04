using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using HyperFetch.Core.Torrents;
using HyperFetch.Torrents;
using MonoTorrent;

namespace HyperFetch.Torrents.Tests;

public sealed class MonoTorrentMagnetIntegrationTests
{
    [Fact]
    public async Task Magnet_ObtainsMetadataAndDownloadsFromLocalSeeder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-Magnet-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await using var tracker = new LocalHttpTracker();
        var torrentPath = Path.Combine(root, "sample.torrent");
        await File.WriteAllBytesAsync(torrentPath, CreateTorrent(tracker.AnnounceUri.AbsoluteUri));
        var torrent = await Torrent.LoadAsync(torrentPath);
        var magnetLink = new MagnetLink(
            torrent.InfoHashes,
            torrent.Name,
            [tracker.AnnounceUri.AbsoluteUri]);
        var options = new TorrentNetworkOptions(EnableDht: false, EnablePeerExchange: false);
        var seedDestination = Path.Combine(root, "seed");
        Directory.CreateDirectory(seedDestination);
        await File.WriteAllTextAsync(Path.Combine(seedDestination, "sample.txt"), "hello");

        var seedService = new MonoTorrentService(Path.Combine(root, "seed-state"), options);
        var magnetService = new MonoTorrentService(Path.Combine(root, "magnet-state"), options);
        try
        {
            var seed = await seedService.OpenTorrentAsync(torrentPath, seedDestination);
            await WaitForAsync(() =>
                seedService.GetTorrents().Single().State == "Seeding" &&
                tracker.PeerCount > 0);

            var magnet = await magnetService.OpenMagnetAsync(
                magnetLink.ToV1String(),
                Path.Combine(root, "magnet-downloads"));
            Assert.Equal("sample.txt", magnet.Name);

            await WaitForAsync(() =>
                magnetService.GetTorrents().Single().Progress >= 100);
            await magnetService.HashCheckAsync(magnet.Id);

            var downloaded = Path.Combine(
                Path.Combine(root, "magnet-downloads"),
                magnet.Files.Single().Path);
            Assert.Equal("hello", await File.ReadAllTextAsync(downloaded));

            await magnetService.DisposeAsync();
            magnetService = new MonoTorrentService(Path.Combine(root, "magnet-state"), options);
            await magnetService.RestoreAsync();
            var restored = Assert.Single(magnetService.GetTorrents());
            Assert.Equal(magnet.Id, restored.Id);
            Assert.Equal("sample.txt", restored.Name);
            await WaitForAsync(() =>
                magnetService.GetTorrents().Single().State == "Seeding");
        }
        finally
        {
            await magnetService.DisposeAsync();
            await seedService.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        Assert.True(condition(), "The local BitTorrent operation did not complete before timeout.");
    }

    private static byte[] CreateTorrent(string trackerUrl)
    {
        using var stream = new MemoryStream();
        var prefix = Encoding.UTF8.GetBytes(
            $"d8:announce{Encoding.UTF8.GetByteCount(trackerUrl)}:{trackerUrl}" +
            "4:infod6:lengthi5e4:name10:sample.txt12:piece lengthi16384e6:pieces20:");
        stream.Write(prefix);
        stream.Write(SHA1.HashData(Encoding.UTF8.GetBytes("hello")));
        stream.Write("ee"u8);
        return stream.ToArray();
    }

    private sealed class LocalHttpTracker : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _shutdown = new();
        private readonly HashSet<IPEndPoint> _peers = [];
        private readonly Task _loop;

        public LocalHttpTracker()
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            var port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();

            AnnounceUri = new Uri($"http://127.0.0.1:{port}/announce");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _loop = RunAsync();
        }

        public Uri AnnounceUri { get; }

        public int PeerCount
        {
            get
            {
                lock (_peers)
                {
                    return _peers.Count;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            _shutdown.Cancel();
            _listener.Close();
            try
            {
                await _loop;
            }
            catch (HttpListenerException) when (_shutdown.IsCancellationRequested)
            {
            }
            catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested)
            {
            }

            _shutdown.Dispose();
        }

        private async Task RunAsync()
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var context = await _listener.GetContextAsync();
                await RespondAsync(context);
            }
        }

        private async Task RespondAsync(HttpListenerContext context)
        {
            var query = context.Request.QueryString;
            if (!int.TryParse(query["port"], out var port) || port is < 1 or > 65535)
            {
                context.Response.StatusCode = 400;
                context.Response.Close();
                return;
            }

            var endpoint = new IPEndPoint(context.Request.RemoteEndPoint!.Address.MapToIPv4(), port);
            List<IPEndPoint> peers;
            lock (_peers)
            {
                if (query["event"] == "stopped")
                {
                    _peers.Remove(endpoint);
                }
                else
                {
                    _peers.Add(endpoint);
                }

                peers = _peers.Where(peer => !peer.Equals(endpoint)).ToList();
            }

            var compactPeers = new byte[peers.Count * 6];
            for (var index = 0; index < peers.Count; index++)
            {
                peers[index].Address.GetAddressBytes().CopyTo(compactPeers, index * 6);
                BinaryPrimitives.WriteUInt16BigEndian(
                    compactPeers.AsSpan(index * 6 + 4, 2),
                    checked((ushort)peers[index].Port));
            }

            using var response = new MemoryStream();
            response.Write("d8:intervali2e5:peers"u8);
            response.Write(Encoding.ASCII.GetBytes($"{compactPeers.Length}:"));
            response.Write(compactPeers);
            response.Write("e"u8);
            context.Response.ContentType = "text/plain";
            context.Response.ContentLength64 = response.Length;
            await context.Response.OutputStream.WriteAsync(response.ToArray());
            context.Response.Close();
        }
    }
}

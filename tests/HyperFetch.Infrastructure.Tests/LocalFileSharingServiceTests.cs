using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using HyperFetch.Core.Sharing;
using HyperFetch.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyperFetch.Infrastructure.Tests;

public sealed class LocalFileSharingServiceTests
{
    [Fact]
    public async Task PeerCanListAndDownloadOnlyExplicitlySharedFiles()
    {
        var root = Directory.CreateTempSubdirectory("xsave-share-test-");
        try
        {
            var sharedPath = Path.Combine(root.FullName, "shared.txt");
            var privatePath = Path.Combine(root.FullName, "private.txt");
            var destination = Path.Combine(root.FullName, "received");
            const string contents = "fichier partagé sur le réseau local";
            await File.WriteAllTextAsync(sharedPath, contents);
            await File.WriteAllTextAsync(privatePath, "ne pas partager");

            await using var sender = CreateService();
            await using var receiver = CreateService();
            var shared = Assert.Single(sender.AddSharedFiles([sharedPath]));
            await sender.StartAsync();
            await receiver.StartAsync();
            var peer = new LocalSharePeer(
                Guid.NewGuid().ToString("N"),
                "ordinateur-test",
                "127.0.0.1",
                sender.Port,
                1);

            var files = await receiver.GetPeerFilesAsync(peer);
            var listed = Assert.Single(files);
            Assert.Equal(shared.Name, listed.Name);
            Assert.Equal(shared.Length, listed.Length);

            var downloadedPath = await receiver.DownloadFileAsync(peer, listed, destination);

            Assert.Equal(contents, await File.ReadAllTextAsync(downloadedPath));
            Assert.Equal("shared.txt", Path.GetFileName(downloadedPath));
            Assert.False(File.Exists(Path.Combine(destination, "private.txt")));
        }
        finally
        {
            Directory.Delete(root.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadUsesANewNameInsteadOfOverwritingAnExistingFile()
    {
        var root = Directory.CreateTempSubdirectory("xsave-share-collision-");
        try
        {
            var source = Path.Combine(root.FullName, "report.txt");
            var destination = Path.Combine(root.FullName, "received");
            await File.WriteAllTextAsync(source, "from peer");
            Directory.CreateDirectory(destination);
            await File.WriteAllTextAsync(Path.Combine(destination, "report.txt"), "keep local file");

            await using var sender = CreateService();
            await using var receiver = CreateService();
            var file = Assert.Single(sender.AddSharedFiles([source]));
            await sender.StartAsync();
            await receiver.StartAsync();
            var peer = new LocalSharePeer(
                Guid.NewGuid().ToString("N"),
                "ordinateur-test",
                "127.0.0.1",
                sender.Port,
                1);

            var downloadedPath = await receiver.DownloadFileAsync(peer, file, destination);

            Assert.Equal("report (1).txt", Path.GetFileName(downloadedPath));
            Assert.Equal("keep local file", await File.ReadAllTextAsync(Path.Combine(destination, "report.txt")));
            Assert.Equal("from peer", await File.ReadAllTextAsync(downloadedPath));
        }
        finally
        {
            Directory.Delete(root.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadRejectsUnsafeRemoteFileNames()
    {
        await using var service = CreateService();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadFileAsync(
            new LocalSharePeer(Guid.NewGuid().ToString("N"), "peer", "127.0.0.1", 12345, 1),
            new LocalSharedFile(Guid.NewGuid().ToString("N"), "..\\outside.txt", 1),
            Path.GetTempPath()));
    }

    [Fact]
    public async Task DiscoveryAddsPeersAnnouncedOnTheLocalNetwork()
    {
        using var reservation = new UdpClient(0);
        var discoveryPort = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port;
        reservation.Dispose();
        await using var service = new LocalFileSharingService(
            NullLogger<LocalFileSharingService>.Instance,
            discoveryPort);
        await service.StartAsync();

        var peerId = Guid.NewGuid();
        var announcement = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            id = peerId,
            deviceName = "ordinateur-test",
            port = 45678,
            sharedFileCount = 2
        });
        using var announcer = new UdpClient();
        await announcer.SendAsync(announcement, new IPEndPoint(IPAddress.Loopback, discoveryPort));

        var timeout = DateTimeOffset.UtcNow.AddSeconds(3);
        IReadOnlyList<LocalSharePeer> peers;
        do
        {
            peers = service.GetPeers();
            if (peers.Count > 0)
            {
                break;
            }

            await Task.Delay(20);
        }
        while (DateTimeOffset.UtcNow < timeout);

        var peer = Assert.Single(peers);
        Assert.Equal(peerId.ToString("N"), peer.Id);
        Assert.Equal("ordinateur-test", peer.DeviceName);
        Assert.Equal("127.0.0.1", peer.Address);
        Assert.Equal(2, peer.SharedFileCount);
    }

    private static LocalFileSharingService CreateService() =>
        new(NullLogger<LocalFileSharingService>.Instance, discoveryPort: 0);
}

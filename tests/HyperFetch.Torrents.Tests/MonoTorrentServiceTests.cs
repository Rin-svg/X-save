using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
using HyperFetch.Core.Torrents;
using HyperFetch.Torrents;

namespace HyperFetch.Torrents.Tests;

public sealed class MonoTorrentServiceTests
{
    [Fact]
    public async Task OpenTorrent_RestoreAndFileSelection_PersistAcrossServiceRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var torrentPath = Path.Combine(root, "sample.torrent");
        await File.WriteAllBytesAsync(torrentPath, CreateTorrent("sample.txt"));
        var options = new TorrentNetworkOptions(EnableDht: false, EnablePeerExchange: false);
        var destination = Path.Combine(root, "downloads");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "sample.txt"), "hello");

        var service = new MonoTorrentService(root, options);
        var serviceDisposed = false;
        try
        {
            var opened = await service.OpenTorrentAsync(torrentPath, destination);
            Assert.Equal("sample.txt", opened.Name);
            Assert.Equal(5, opened.Size);
            Assert.Equal(0, opened.Ratio);

            await service.PauseAsync(opened.Id);
            await service.ResumeAsync(opened.Id);
            await WaitForStateAsync(service, opened.Id, "Seeding");
            await service.StopAsync(opened.Id);
            await service.HashCheckAsync(opened.Id);

            await service.SetFileSelectionAsync(opened.Id, []);
            await service.DisposeAsync();
            serviceDisposed = true;

            var restoredService = new MonoTorrentService(root, options);
            try
            {
                await restoredService.RestoreAsync();
                var restored = Assert.Single(restoredService.GetTorrents());
                Assert.Equal(opened.Id, restored.Id);
                Assert.False(Assert.Single(restored.Files).IsSelected);

                await restoredService.RemoveAsync(restored.Id, deleteData: false);
                Assert.Empty(restoredService.GetTorrents());
            }
            finally
            {
                await restoredService.DisposeAsync();
            }
        }
        finally
        {
            if (!serviceDisposed)
            {
                await service.DisposeAsync();
            }

            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OpenTorrent_MaliciousPath_IsRejectedBeforeTorrentIsRegistered()
    {
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var torrentPath = Path.Combine(root, "unsafe.torrent");
        await File.WriteAllBytesAsync(torrentPath, CreateTorrent("../outside.txt"));
        var service = new MonoTorrentService(root, new TorrentNetworkOptions(false, false));

        try
        {
            await Assert.ThrowsAsync<ArgumentException>(() =>
                service.OpenTorrentAsync(torrentPath, Path.Combine(root, "downloads")));

            Assert.Empty(service.GetTorrents());
            Assert.Empty(Directory.GetFiles(Path.Combine(root, "Torrents"), "*.torrent"));
        }
        finally
        {
            await service.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] CreateTorrent(string fileName)
    {
        using var stream = new MemoryStream();
        var prefix = Encoding.UTF8.GetBytes($"d4:infod6:lengthi5e4:name{fileName.Length}:{fileName}" +
                                            "12:piece lengthi16384e6:pieces20:");
        stream.Write(prefix);
        stream.Write(SHA1.HashData(Encoding.UTF8.GetBytes("hello")));
        stream.Write("eee"u8);
        return stream.ToArray();
    }

    private static async Task WaitForStateAsync(
        MonoTorrentService service,
        Guid torrentId,
        string expectedState)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            var torrent = Assert.Single(service.GetTorrents());
            if (torrent.Id == torrentId && torrent.State == expectedState)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        Assert.Fail($"Torrent did not reach state '{expectedState}'.");
    }
}

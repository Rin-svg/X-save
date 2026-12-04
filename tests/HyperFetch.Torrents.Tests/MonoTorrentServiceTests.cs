using System.Text;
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

        var service = new MonoTorrentService(root, options);
        var serviceDisposed = false;
        try
        {
            var opened = await service.OpenTorrentAsync(torrentPath, Path.Combine(root, "downloads"));
            Assert.Equal("sample.txt", opened.Name);
            Assert.Equal(5, opened.Size);
            Assert.Equal(0, opened.Ratio);

            await service.PauseAsync(opened.Id);
            await service.ResumeAsync(opened.Id);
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
        var bytes = $"d4:infod6:lengthi5e4:name{fileName.Length}:{fileName}" +
                    "12:piece lengthi16384e6:pieces20:12345678901234567890eee";
        return Encoding.UTF8.GetBytes(bytes);
    }
}

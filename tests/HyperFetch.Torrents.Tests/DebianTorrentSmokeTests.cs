using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using HyperFetch.Core.Torrents;
using HyperFetch.Torrents;
using MonoTorrent;

namespace HyperFetch.Torrents.Tests;

public sealed class DebianTorrentSmokeTests
{
    [Trait("Category", "Network")]
    [Fact]
    public async Task DebianMagnetLink_ResolvesMetadataFromPublicSwarm()
    {
        const string baseUrl = "https://cdimage.debian.org/debian-cd/current/amd64/bt-cd/";
        const string torrentName = "debian-13.8.0-amd64-netinst.iso.torrent";
        const string imageName = "debian-13.8.0-amd64-netinst.iso";
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-Magnet-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var torrentPath = Path.Combine(root, torrentName);
        await File.WriteAllBytesAsync(
            torrentPath,
            await httpClient.GetByteArrayAsync(new Uri(new Uri(baseUrl), torrentName)));
        var torrent = await Torrent.LoadAsync(torrentPath);
        var magnetLink = new MagnetLink(
            torrent.InfoHashes,
            torrent.Name,
            torrent.AnnounceUrls.SelectMany(tier => tier).ToList());
        var service = new MonoTorrentService(
            Path.Combine(root, "state"),
            new TorrentNetworkOptions(EnableDht: true, EnablePeerExchange: true));

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            var snapshot = await service.OpenMagnetAsync(
                magnetLink.ToV1String(),
                Path.Combine(root, "downloads"),
                timeout.Token);

            Assert.Equal(imageName, snapshot.Name);
            Assert.Equal(794_820_608, snapshot.Size);
        }
        finally
        {
            await service.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    [Trait("Category", "Network")]
    [Fact]
    public async Task DebianNetinstTorrent_DownloadsAndMatchesPublishedSha256()
    {
        const string baseUrl = "https://cdimage.debian.org/debian-cd/current/amd64/bt-cd/";
        const string torrentName = "debian-13.8.0-amd64-netinst.iso.torrent";
        const string imageName = "debian-13.8.0-amd64-netinst.iso";
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-Debian-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var torrentPath = Path.Combine(root, torrentName);
        await File.WriteAllBytesAsync(
            torrentPath,
            await httpClient.GetByteArrayAsync(new Uri(new Uri(baseUrl), torrentName)));
        var checksumLines = await httpClient.GetStringAsync(new Uri(new Uri(baseUrl), "SHA256SUMS"));
        var expectedHash = checksumLines
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Single(parts => parts.Length >= 2 && parts[^1] == imageName)[0];

        var destination = Path.Combine(root, "downloads");
        var service = new MonoTorrentService(
            Path.Combine(root, "state"),
            new TorrentNetworkOptions(EnableDht: true, EnablePeerExchange: true));
        try
        {
            var torrent = await service.OpenTorrentAsync(torrentPath, destination);
            Assert.Equal(imageName, torrent.Name);
            Assert.Equal(794_820_608, torrent.Size);

            var timer = Stopwatch.StartNew();
            var lastReportedProgress = -1d;
            while (timer.Elapsed < TimeSpan.FromMinutes(30))
            {
                var current = Assert.Single(service.GetTorrents());
                if (current.Progress >= 100)
                {
                    break;
                }

                if (current.Progress >= lastReportedProgress + 5)
                {
                    lastReportedProgress = current.Progress;
                    Console.WriteLine($"Debian torrent progress: {current.Progress:0.0}%");
                }

                await Task.Delay(TimeSpan.FromSeconds(2));
            }

            var completed = Assert.Single(service.GetTorrents());
            Assert.True(completed.Progress >= 100, $"Timed out at {completed.Progress:0.0}% after {timer.Elapsed}.");

            await service.HashCheckAsync(completed.Id);
            var imagePath = Path.Combine(destination, completed.Files.Single().Path);
            Assert.True(File.Exists(imagePath), $"Expected downloaded image at '{imagePath}'.");
            await using var imageStream = File.OpenRead(imagePath);
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(imageStream)).ToLowerInvariant();
            Assert.Equal(expectedHash, actualHash);
        }
        finally
        {
            await service.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }
}

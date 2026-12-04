using System.Text;
using HyperFetch.Torrents;
using MonoTorrent;

namespace HyperFetch.Torrents.Tests;

public sealed class TorrentMetadataValidationTests
{
    [Fact]
    public void ValidateFilePaths_MaliciousTorrentMetadata_IsRejected()
    {
        var torrent = Torrent.Load(CreateTorrent("../evil.txt"));

        Assert.Throws<ArgumentException>(() =>
            TorrentPathValidator.ValidateFilePaths(torrent.Files.Select(file => file.Path)));
    }

    [Fact]
    public void ValidateFilePaths_SingleFileTorrent_IsAccepted()
    {
        var torrent = Torrent.Load(CreateTorrent("release.iso"));

        TorrentPathValidator.ValidateFilePaths(torrent.Files.Select(file => file.Path));
    }

    private static byte[] CreateTorrent(string fileName)
    {
        var bytes = $"d4:infod6:lengthi5e4:name{fileName.Length}:{fileName}" +
                    "12:piece lengthi16384e6:pieces20:12345678901234567890eee";
        return Encoding.UTF8.GetBytes(bytes);
    }
}

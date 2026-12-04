namespace HyperFetch.Core.Torrents;

public sealed record TorrentFileSnapshot(string Path, long Length, double Progress, bool IsSelected);

public sealed record TorrentPeerSnapshot(
    string Address,
    string Client,
    long DownloadRate,
    long UploadRate);

public sealed record TorrentSnapshot(
    Guid Id,
    string Name,
    string State,
    double Progress,
    long DownloadRate,
    long UploadRate,
    long DownloadedBytes,
    long UploadedBytes,
    long Size,
    string DestinationDirectory,
    IReadOnlyList<TorrentFileSnapshot> Files,
    IReadOnlyList<TorrentPeerSnapshot> Peers,
    int SeedCount,
    int LeecherCount)
{
    public double Ratio => DownloadedBytes == 0 ? 0 : (double)UploadedBytes / DownloadedBytes;
}

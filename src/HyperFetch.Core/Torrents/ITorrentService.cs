namespace HyperFetch.Core.Torrents;

public interface ITorrentService : IAsyncDisposable
{
    IReadOnlyList<TorrentSnapshot> GetTorrents();
    void ConfigureNetworkOptions(TorrentNetworkOptions options);
    Task RestoreAsync(CancellationToken cancellationToken = default);
    Task<TorrentSnapshot> OpenTorrentAsync(string torrentPath, string destinationDirectory, CancellationToken cancellationToken = default);
    Task<TorrentSnapshot> OpenMagnetAsync(string magnetUri, string destinationDirectory, CancellationToken cancellationToken = default);
    Task PauseAsync(Guid torrentId, CancellationToken cancellationToken = default);
    Task ResumeAsync(Guid torrentId, CancellationToken cancellationToken = default);
    Task StopAsync(Guid torrentId, CancellationToken cancellationToken = default);
    Task RemoveAsync(Guid torrentId, bool deleteData, CancellationToken cancellationToken = default);
    Task HashCheckAsync(Guid torrentId, CancellationToken cancellationToken = default);
    Task SetFileSelectionAsync(
        Guid torrentId,
        IReadOnlyCollection<string> selectedFilePaths,
        CancellationToken cancellationToken = default);
}

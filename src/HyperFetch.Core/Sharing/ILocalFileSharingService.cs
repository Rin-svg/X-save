namespace HyperFetch.Core.Sharing;

public interface ILocalFileSharingService : IAsyncDisposable
{
    bool IsRunning { get; }

    int Port { get; }

    Task StartAsync(CancellationToken cancellationToken = default);

    Task StopAsync();

    IReadOnlyList<LocalSharePeer> GetPeers();

    IReadOnlyList<LocalSharedFile> GetSharedFiles();

    IReadOnlyList<LocalSharedFile> AddSharedFiles(IEnumerable<string> paths);

    IReadOnlyList<LocalSharedFile> RemoveSharedFile(string id);

    Task<IReadOnlyList<LocalSharedFile>> GetPeerFilesAsync(
        LocalSharePeer peer,
        CancellationToken cancellationToken = default);

    Task<string> DownloadFileAsync(
        LocalSharePeer peer,
        LocalSharedFile file,
        string destinationDirectory,
        CancellationToken cancellationToken = default);
}

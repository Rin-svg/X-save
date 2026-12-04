namespace HyperFetch.Core.Downloads;

public interface IDownloadService
{
    Task<DownloadResult> DownloadAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadRequest>> GetResumableDownloadsAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default);

    Task DiscardPartialDownloadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default);
}

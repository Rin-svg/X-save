namespace HyperFetch.Core.Downloads;

public interface IDownloadHistoryStore
{
    Task AddAsync(DownloadHistoryEntry entry, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DownloadHistoryEntry>> SearchAsync(
        string? query = null,
        CancellationToken cancellationToken = default);
}

namespace HyperFetch.Core.Downloads;

public sealed record DownloadHistoryEntry(
    long Id,
    string Source,
    string FilePath,
    long BytesDownloaded,
    DateTimeOffset CompletedAt);

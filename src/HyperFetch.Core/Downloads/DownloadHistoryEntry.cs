namespace HyperFetch.Core.Downloads;

public sealed record DownloadHistoryEntry(
    string Source,
    string FilePath,
    long BytesDownloaded,
    DateTimeOffset CompletedAt);

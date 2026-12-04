namespace HyperFetch.Core.Downloads;

public sealed record DownloadResult(
    string FilePath,
    long BytesDownloaded,
    bool UsedSingleConnectionFallback = false);

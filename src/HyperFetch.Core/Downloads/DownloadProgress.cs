namespace HyperFetch.Core.Downloads;

public sealed record DownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    int ActiveConnections,
    bool IsSegmented,
    bool UsedSingleConnectionFallback = false);

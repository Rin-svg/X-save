namespace HyperFetch.Downloads;

public sealed class HttpDownloadOptions
{
    public int MaxConcurrentDownloads { get; init; } = 2;

    public int MaxConnections { get; init; } = 8;

    public long GlobalMaxDownloadBytesPerSecond { get; set; }

    public int SegmentSizeBytes { get; init; } = 1024 * 1024;

    public int MinimumSegmentedSizeBytes { get; init; } = 2 * 1024 * 1024;

    public int BufferSizeBytes { get; init; } = 128 * 1024;

    internal void Validate()
    {
        if (MaxConcurrentDownloads < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrentDownloads));
        }

        if (MaxConnections < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConnections));
        }

        if (SegmentSizeBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(SegmentSizeBytes));
        }

        if (MinimumSegmentedSizeBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MinimumSegmentedSizeBytes));
        }

        if (BufferSizeBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(BufferSizeBytes));
        }

        if (GlobalMaxDownloadBytesPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(GlobalMaxDownloadBytesPerSecond));
        }
    }
}

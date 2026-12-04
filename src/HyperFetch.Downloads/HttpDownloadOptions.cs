namespace HyperFetch.Downloads;

public sealed class HttpDownloadOptions
{
    public int MaxConnections { get; init; } = 8;

    public int SegmentSizeBytes { get; init; } = 1024 * 1024;

    public int MinimumSegmentedSizeBytes { get; init; } = 2 * 1024 * 1024;

    public int BufferSizeBytes { get; init; } = 128 * 1024;

    internal void Validate()
    {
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
    }
}

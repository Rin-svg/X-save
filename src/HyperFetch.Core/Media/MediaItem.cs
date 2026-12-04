namespace HyperFetch.Core.Media;

public sealed record MediaItem(
    string Id,
    string Title,
    string Artist,
    TimeSpan? Duration,
    Uri? ThumbnailUrl);

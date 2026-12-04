namespace HyperFetch.Core.Media;

public interface IMediaCatalog
{
    Task<MediaItem> GetVideoAsync(
        MediaSource source,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
        MediaSource source,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
        MediaSource source,
        CancellationToken cancellationToken = default);
}

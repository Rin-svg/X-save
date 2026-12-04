using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public interface IYoutubeMediaClient
{
    Task<MediaItem> GetVideoAsync(string videoId, CancellationToken cancellationToken);

    Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
        string videoId,
        CancellationToken cancellationToken);

    IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
        string playlistId,
        CancellationToken cancellationToken);
}

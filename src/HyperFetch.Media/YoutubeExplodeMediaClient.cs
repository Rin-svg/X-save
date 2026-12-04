using HyperFetch.Core.Media;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace HyperFetch.Media;

internal sealed class YoutubeExplodeMediaClient : IYoutubeMediaClient
{
    private readonly YoutubeClient _client = new();

    public async Task<MediaItem> GetVideoAsync(
        string videoId,
        CancellationToken cancellationToken)
    {
        var video = await _client.Videos.GetAsync(VideoId.Parse(videoId), cancellationToken)
            .ConfigureAwait(false);
        return ToMediaItem(video);
    }

    public async IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
        string playlistId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var video in _client.Playlists
            .GetVideosAsync(PlaylistId.Parse(playlistId), cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return ToMediaItem(video);
        }
    }

    private static MediaItem ToMediaItem(IVideo video)
    {
        var thumbnailUrl = video.Thumbnails.FirstOrDefault()?.Url;
        return new MediaItem(
            video.Id.ToString(),
            video.Title,
            video.Author.ChannelTitle,
            video.Duration,
            thumbnailUrl is null ? null : new Uri(thumbnailUrl, UriKind.Absolute));
    }
}

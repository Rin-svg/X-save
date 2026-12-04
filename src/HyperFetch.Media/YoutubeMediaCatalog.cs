using System.Runtime.CompilerServices;
using HyperFetch.Core.Media;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace HyperFetch.Media;

public sealed class YoutubeMediaCatalog : IMediaCatalog
{
    private readonly IYoutubeMediaClient _client;

    public YoutubeMediaCatalog()
        : this(new YoutubeExplodeMediaClient())
    {
    }

    public YoutubeMediaCatalog(IYoutubeMediaClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task<MediaItem> GetVideoAsync(
        MediaSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != MediaSourceKind.Video)
        {
            throw new ArgumentException("La source doit désigner une vidéo YouTube.", nameof(source));
        }

        if (!YoutubeSourceParser.IsValidVideoId(source.Id) ||
            VideoId.TryParse(source.Id) is not { } videoId ||
            videoId.ToString() != source.Id)
        {
            throw new ArgumentException("L’identifiant de vidéo YouTube est invalide.", nameof(source));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return _client.GetVideoAsync(videoId.ToString(), cancellationToken);
    }

    public Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
        MediaSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != MediaSourceKind.Video)
        {
            throw new ArgumentException("La source doit désigner une vidéo YouTube.", nameof(source));
        }

        if (!YoutubeSourceParser.IsValidVideoId(source.Id) ||
            VideoId.TryParse(source.Id) is not { } videoId ||
            videoId.ToString() != source.Id)
        {
            throw new ArgumentException("L’identifiant de vidéo YouTube est invalide.", nameof(source));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return _client.GetVideoStreamsAsync(videoId.ToString(), cancellationToken);
    }

    public async IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
        MediaSource source,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Kind != MediaSourceKind.Playlist)
        {
            throw new ArgumentException("La source doit désigner une playlist YouTube.", nameof(source));
        }

        if (!YoutubeSourceParser.IsValidPlaylistId(source.Id) ||
            PlaylistId.TryParse(source.Id) is not { } playlistId ||
            playlistId.ToString() != source.Id)
        {
            throw new ArgumentException("L’identifiant de playlist YouTube est invalide.", nameof(source));
        }

        await foreach (var video in _client.GetPlaylistVideosAsync(playlistId.ToString(), cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            yield return video;
        }
    }
}

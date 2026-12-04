using HyperFetch.Core.Media;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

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

    public async Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
        string videoId,
        CancellationToken cancellationToken)
    {
        var manifest = await _client.Videos.Streams
            .GetManifestAsync(VideoId.Parse(videoId), cancellationToken)
            .ConfigureAwait(false);

        return manifest.Streams
            .Select(ToStreamOption)
            .Where(option => option is not null)
            .Select(option => option!)
            .OrderByDescending(option => option.Height ?? 0)
            .ThenByDescending(option => option.BitrateBitsPerSecond)
            .ToArray();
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

    private static MediaStreamOption? ToStreamOption(IStreamInfo stream)
    {
        if (!Uri.TryCreate(stream.Url, UriKind.Absolute, out var streamUri) ||
            !streamUri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase) ||
            !TryGetItag(streamUri, out var itag))
        {
            return null;
        }

        MediaStreamKind kind;
        string codec;
        string? quality;
        int? width;
        int? height;
        switch (stream)
        {
            case AudioOnlyStreamInfo audio:
                kind = MediaStreamKind.AudioOnly;
                codec = audio.AudioCodec;
                quality = null;
                width = null;
                height = null;
                break;
            case VideoOnlyStreamInfo video:
                kind = MediaStreamKind.VideoOnly;
                codec = video.VideoCodec;
                quality = video.VideoQuality.Label;
                width = video.VideoResolution.Width;
                height = video.VideoResolution.Height;
                break;
            case MuxedStreamInfo muxed:
                kind = MediaStreamKind.AudioAndVideo;
                codec = $"{muxed.VideoCodec}, {muxed.AudioCodec}";
                quality = muxed.VideoQuality.Label;
                width = muxed.VideoResolution.Width;
                height = muxed.VideoResolution.Height;
                break;
            default:
                return null;
        }

        return new MediaStreamOption(
            itag,
            kind,
            stream.Container.Name,
            codec,
            stream.Bitrate.BitsPerSecond,
            stream.Size.Bytes,
            quality,
            width,
            height);
    }

    private static bool TryGetItag(Uri streamUri, out string itag)
    {
        foreach (var parameter in streamUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = parameter.IndexOf('=');
            if (separator <= 0 ||
                !parameter[..separator].Equals("itag", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = Uri.UnescapeDataString(parameter[(separator + 1)..]);
            if (int.TryParse(value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                itag = value;
                return true;
            }
        }

        itag = string.Empty;
        return false;
    }
}

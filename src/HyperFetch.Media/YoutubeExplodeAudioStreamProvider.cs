using YoutubeExplode;
using YoutubeExplode.Videos;

namespace HyperFetch.Media;

public sealed class YoutubeExplodeAudioStreamProvider : IYoutubeAudioStreamProvider
{
    private readonly YoutubeClient _youtubeClient = new();

    public async Task<Uri> GetAudioStreamUriAsync(
        string videoId,
        CancellationToken cancellationToken)
    {
        if (!YoutubeSourceParser.IsValidVideoId(videoId) ||
            VideoId.TryParse(videoId) is not { } parsedVideoId ||
            parsedVideoId.ToString() != videoId)
        {
            throw new ArgumentException("L’identifiant de vidéo YouTube est invalide.", nameof(videoId));
        }

        var streams = await _youtubeClient.Videos.Streams
            .GetManifestAsync(parsedVideoId, cancellationToken)
            .ConfigureAwait(false);
        var audioStream = streams.GetAudioOnlyStreams()
            .OrderByDescending(stream => stream.Bitrate.BitsPerSecond)
            .FirstOrDefault();
        if (audioStream is null ||
            !Uri.TryCreate(audioStream.Url, UriKind.Absolute, out var streamUri) ||
            streamUri.Scheme != Uri.UriSchemeHttps ||
            !streamUri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Aucun flux audio HTTPS compatible n’est disponible pour cette vidéo.");
        }

        return streamUri;
    }
}

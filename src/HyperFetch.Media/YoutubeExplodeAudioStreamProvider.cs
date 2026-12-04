using YoutubeExplode;
using YoutubeExplode.Videos;
using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed class YoutubeExplodeAudioStreamProvider : IYoutubeSelectedAudioStreamProvider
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
        if (audioStream is null)
        {
            throw new InvalidOperationException("Aucun flux audio HTTPS compatible n’est disponible pour cette vidéo.");
        }

        return ValidateStreamUri(audioStream.Url);
    }

    public async Task<Uri> GetAudioStreamUriAsync(
        string videoId,
        MediaStreamOption audioStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audioStream);
        if (!YoutubeSourceParser.IsValidVideoId(videoId) ||
            VideoId.TryParse(videoId) is not { } parsedVideoId ||
            parsedVideoId.ToString() != videoId)
        {
            throw new ArgumentException("L’identifiant de vidéo YouTube est invalide.", nameof(videoId));
        }

        if (audioStream.Kind != MediaStreamKind.AudioOnly ||
            !int.TryParse(audioStream.Id, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            throw new ArgumentException("Le flux sélectionné n’est pas un flux audio valide.", nameof(audioStream));
        }

        var streams = await _youtubeClient.Videos.Streams
            .GetManifestAsync(parsedVideoId, cancellationToken)
            .ConfigureAwait(false);
        var selectedStream = streams.GetAudioOnlyStreams()
            .FirstOrDefault(stream => TryGetItag(stream.Url) == audioStream.Id);
        if (selectedStream is null)
        {
            throw new InvalidOperationException("Le flux audio sélectionné n’est plus disponible pour cette vidéo.");
        }

        return ValidateStreamUri(selectedStream.Url);
    }

    private static Uri ValidateStreamUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var streamUri) ||
            streamUri.Scheme != Uri.UriSchemeHttps ||
            !streamUri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Aucun flux audio HTTPS compatible n’est disponible pour cette vidéo.");
        }

        return streamUri;
    }

    private static string? TryGetItag(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        foreach (var parameter in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = parameter.IndexOf('=');
            if (separator <= 0 ||
                !parameter[..separator].Equals("itag", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = Uri.UnescapeDataString(parameter[(separator + 1)..]);
            return int.TryParse(value, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _)
                ? value
                : null;
        }

        return null;
    }
}

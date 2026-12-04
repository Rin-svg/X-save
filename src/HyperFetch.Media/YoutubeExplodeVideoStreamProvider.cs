using HyperFetch.Core.Media;
using YoutubeExplode;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;

namespace HyperFetch.Media;

public sealed class YoutubeExplodeVideoStreamProvider : IYoutubeVideoStreamProvider
{
    private readonly YoutubeClient _youtubeClient = new();

    public async Task<YoutubeStreamUris> GetStreamUrisAsync(
        string videoId,
        MediaStreamOption videoStream,
        MediaStreamOption audioStream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(videoStream);
        ArgumentNullException.ThrowIfNull(audioStream);

        if (!YoutubeSourceParser.IsValidVideoId(videoId) ||
            VideoId.TryParse(videoId) is not { } parsedVideoId ||
            parsedVideoId.ToString() != videoId)
        {
            throw new ArgumentException("L’identifiant de vidéo YouTube est invalide.", nameof(videoId));
        }

        ValidateSelectedStream(videoStream, MediaStreamKind.VideoOnly, nameof(videoStream));
        ValidateSelectedStream(audioStream, MediaStreamKind.AudioOnly, nameof(audioStream));

        var manifest = await _youtubeClient.Videos.Streams
            .GetManifestAsync(parsedVideoId, cancellationToken)
            .ConfigureAwait(false);
        var selectedVideoStream = manifest.GetVideoOnlyStreams()
            .FirstOrDefault(stream => TryGetItag(stream.Url) == videoStream.Id);
        var selectedAudioStream = manifest.GetAudioOnlyStreams()
            .FirstOrDefault(stream => TryGetItag(stream.Url) == audioStream.Id);

        if (selectedVideoStream is null || selectedAudioStream is null)
        {
            throw new InvalidOperationException("Un des flux sélectionnés n’est plus disponible pour cette vidéo.");
        }

        return new YoutubeStreamUris(
            ValidateStreamUri(selectedVideoStream.Url),
            ValidateStreamUri(selectedAudioStream.Url));
    }

    private static void ValidateSelectedStream(
        MediaStreamOption stream,
        MediaStreamKind expectedKind,
        string parameterName)
    {
        if (stream.Kind != expectedKind ||
            !int.TryParse(stream.Id, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            throw new ArgumentException("Le flux sélectionné ne correspond pas au type attendu.", parameterName);
        }
    }

    private static Uri ValidateStreamUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("YoutubeExplode a renvoyé un flux vidéo non sécurisé.");
        }

        return uri;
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

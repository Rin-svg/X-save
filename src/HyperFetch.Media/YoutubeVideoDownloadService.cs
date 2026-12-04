using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed class YoutubeVideoDownloadService
{
    private readonly IDownloadService _downloadService;
    private readonly IYoutubeVideoStreamProvider _streamProvider;
    private readonly FfmpegVideoMerger _merger;

    public YoutubeVideoDownloadService(
        IDownloadService downloadService,
        IYoutubeVideoStreamProvider streamProvider,
        FfmpegVideoMerger merger)
    {
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _streamProvider = streamProvider ?? throw new ArgumentNullException(nameof(streamProvider));
        _merger = merger ?? throw new ArgumentNullException(nameof(merger));
    }

    public async Task<string> DownloadAsync(
        MediaItem video,
        MediaStreamOption videoStream,
        MediaStreamOption audioStream,
        string destinationDirectory,
        string container,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(videoStream);
        ArgumentNullException.ThrowIfNull(audioStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(container);

        if (!YoutubeSourceParser.IsValidVideoId(video.Id) ||
            !IsValidStream(videoStream, MediaStreamKind.VideoOnly) ||
            !IsValidStream(audioStream, MediaStreamKind.AudioOnly))
        {
            throw new ArgumentException("La vidéo et les flux sélectionnés doivent être valides.");
        }

        if (!container.Equals("mp4", StringComparison.OrdinalIgnoreCase) &&
            !container.Equals("mkv", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentOutOfRangeException(nameof(container), "Conteneurs pris en charge : mp4 et mkv.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var streamUris = await _streamProvider.GetStreamUrisAsync(
            video.Id,
            videoStream,
            audioStream,
            cancellationToken).ConfigureAwait(false);
        ValidateStreamUri(streamUris.Video);
        ValidateStreamUri(streamUris.Audio);

        var temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            $"HyperFetch.Media.{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var videoPath = await DownloadStreamAsync(
                streamUris.Video,
                Path.Combine(temporaryDirectory, "video.stream"),
                cancellationToken).ConfigureAwait(false);
            var audioPath = await DownloadStreamAsync(
                streamUris.Audio,
                Path.Combine(temporaryDirectory, "audio.stream"),
                cancellationToken).ConfigureAwait(false);

            return await _merger.MergeAsync(
                videoPath,
                audioPath,
                destinationDirectory,
                video.Title,
                container,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    private async Task<string> DownloadStreamAsync(
        Uri streamUri,
        string expectedPath,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(expectedPath)
            ?? throw new InvalidOperationException("Le chemin temporaire du flux est invalide.");
        var result = await _downloadService.DownloadAsync(
            new DownloadRequest(streamUri, directory, Path.GetFileName(expectedPath)),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!File.Exists(result.FilePath) || result.BytesDownloaded <= 0)
        {
            throw new InvalidDataException("Le moteur HTTP n’a pas produit le flux attendu.");
        }

        var fullExpectedPath = Path.GetFullPath(expectedPath);
        if (!Path.GetFullPath(result.FilePath).Equals(fullExpectedPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(result.FilePath, fullExpectedPath);
        }

        return fullExpectedPath;
    }

    private static bool IsValidStream(MediaStreamOption stream, MediaStreamKind expectedKind) =>
        stream.Kind == expectedKind &&
        int.TryParse(stream.Id, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out _);

    private static void ValidateStreamUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Un flux vidéo YouTube ne respecte pas les schémas/serveurs autorisés.");
        }
    }
}

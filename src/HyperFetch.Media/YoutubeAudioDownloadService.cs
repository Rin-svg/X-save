using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed class YoutubeAudioDownloadService
{
    private readonly IDownloadService _downloadService;
    private readonly IYoutubeSelectedAudioStreamProvider _streamProvider;
    private readonly IFfmpegProcessRunner _processRunner;
    private readonly Func<string> _ffmpegPathProvider;

    public YoutubeAudioDownloadService(
        IDownloadService downloadService,
        IYoutubeSelectedAudioStreamProvider streamProvider,
        IFfmpegProcessRunner processRunner,
        Func<string> ffmpegPathProvider)
    {
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _streamProvider = streamProvider ?? throw new ArgumentNullException(nameof(streamProvider));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _ffmpegPathProvider = ffmpegPathProvider ?? throw new ArgumentNullException(nameof(ffmpegPathProvider));
    }

    public async Task<string> DownloadAsync(
        MediaItem video,
        MediaStreamOption audioStream,
        string destinationDirectory,
        string format,
        int? bitrateKbps,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(audioStream);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);

        var normalizedFormat = format.ToLowerInvariant();
        if (normalizedFormat is not ("mp3" or "m4a"))
        {
            throw new ArgumentOutOfRangeException(nameof(format), "Formats audio pris en charge : mp3 et m4a.");
        }

        if (normalizedFormat == "mp3" && bitrateKbps is not (128 or 192 or 256 or 320))
        {
            throw new ArgumentOutOfRangeException(nameof(bitrateKbps), "Débit MP3 autorisé : 128, 192, 256 ou 320 kbit/s.");
        }

        if (normalizedFormat == "m4a" &&
            !audioStream.Container.Equals("m4a", StringComparison.OrdinalIgnoreCase) &&
            !audioStream.Codec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Le flux sélectionné n’est pas compatible avec le format M4A.", nameof(audioStream));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var streamUri = await _streamProvider.GetAudioStreamUriAsync(
            video.Id,
            audioStream,
            cancellationToken).ConfigureAwait(false);
        if (!streamUri.IsAbsoluteUri ||
            streamUri.Scheme != Uri.UriSchemeHttps ||
            !streamUri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Le flux audio YouTube ne respecte pas les schémas/serveurs autorisés.");
        }

        var fullDestinationDirectory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullDestinationDirectory);
        var temporaryDirectory = Path.Combine(Path.GetTempPath(), $"HyperFetch.Audio.{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            var sourcePath = Path.Combine(temporaryDirectory, "audio.stream");
            var result = await _downloadService.DownloadAsync(
                new DownloadRequest(streamUri, temporaryDirectory, Path.GetFileName(sourcePath)),
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!File.Exists(result.FilePath) || result.BytesDownloaded <= 0)
            {
                throw new InvalidDataException("Le moteur HTTP n’a pas produit le flux audio attendu.");
            }

            if (!Path.GetFullPath(result.FilePath).Equals(sourcePath, StringComparison.OrdinalIgnoreCase))
            {
                File.Move(result.FilePath, sourcePath);
            }

            if (normalizedFormat == "mp3")
            {
                var converter = new FfmpegMp3Converter(_ffmpegPathProvider(), _processRunner);
                return await converter.ConvertAsync(
                    sourcePath,
                    fullDestinationDirectory,
                    video.Title,
                    video.Artist,
                    bitrateKbps!.Value,
                    cancellationToken).ConfigureAwait(false);
            }

            return MoveToAvailablePath(sourcePath, fullDestinationDirectory, video.Title, "m4a");
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    private static string MoveToAvailablePath(
        string sourcePath,
        string destinationDirectory,
        string title,
        string extension)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var safeTitle = string.Concat(title.Select(character =>
            invalidCharacters.Contains(character) ? '_' : character)).Trim().Trim('.');
        if (string.IsNullOrWhiteSpace(safeTitle))
        {
            safeTitle = "audio";
        }

        var destinationPath = Path.Combine(destinationDirectory, $"{safeTitle}.{extension}");
        for (var suffix = 2; File.Exists(destinationPath); suffix++)
        {
            destinationPath = Path.Combine(destinationDirectory, $"{safeTitle} ({suffix}).{extension}");
        }

        File.Move(sourcePath, destinationPath);
        return destinationPath;
    }
}

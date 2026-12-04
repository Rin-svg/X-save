using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed class YoutubeExplodePlaylistAudioDownloader : IPlaylistAudioDownloader
{
    private readonly IDownloadService _downloadService;
    private readonly IYoutubeAudioStreamProvider _streamProvider;

    public YoutubeExplodePlaylistAudioDownloader(IDownloadService downloadService)
        : this(downloadService, new YoutubeExplodeAudioStreamProvider())
    {
    }

    public YoutubeExplodePlaylistAudioDownloader(
        IDownloadService downloadService,
        IYoutubeAudioStreamProvider streamProvider)
    {
        _downloadService = downloadService ?? throw new ArgumentNullException(nameof(downloadService));
        _streamProvider = streamProvider ?? throw new ArgumentNullException(nameof(streamProvider));
    }

    public async Task DownloadAudioAsync(
        MediaItem video,
        string destinationPath,
        CancellationToken cancellationToken,
        IProgress<DownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (!YoutubeSourceParser.IsValidVideoId(video.Id))
        {
            throw new ArgumentException("L’identifiant de vidéo YouTube est invalide.", nameof(video));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var streamUri = await _streamProvider.GetAudioStreamUriAsync(video.Id, cancellationToken)
            .ConfigureAwait(false);
        if (!streamUri.IsAbsoluteUri ||
            streamUri.Scheme != Uri.UriSchemeHttps ||
            !streamUri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Aucun flux audio HTTPS compatible n’est disponible pour cette vidéo.");
        }

        var fullDestinationPath = Path.GetFullPath(destinationPath);
        var destinationDirectory = Path.GetDirectoryName(fullDestinationPath)
            ?? throw new ArgumentException("Le chemin temporaire audio doit inclure un dossier.", nameof(destinationPath));
        Directory.CreateDirectory(destinationDirectory);

        var result = await _downloadService.DownloadAsync(
            new DownloadRequest(streamUri, destinationDirectory, Path.GetFileName(fullDestinationPath)),
            progress,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!Path.GetFullPath(result.FilePath).Equals(fullDestinationPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(result.FilePath, fullDestinationPath);
        }

        if (!File.Exists(fullDestinationPath) || result.BytesDownloaded <= 0)
        {
            throw new InvalidDataException("Le moteur HTTP n’a pas produit le flux audio attendu.");
        }
    }
}

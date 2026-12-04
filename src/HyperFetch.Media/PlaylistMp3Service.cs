using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public sealed class PlaylistMp3Service
{
    private readonly IMediaCatalog _catalog;
    private readonly IPlaylistAudioDownloader _downloader;
    private readonly Func<FfmpegMp3Converter> _converterFactory;

    public PlaylistMp3Service(
        IMediaCatalog catalog,
        IPlaylistAudioDownloader downloader,
        FfmpegMp3Converter converter)
        : this(catalog, downloader, () => converter)
    {
    }

    public PlaylistMp3Service(
        IMediaCatalog catalog,
        IPlaylistAudioDownloader downloader,
        Func<FfmpegMp3Converter> converterFactory)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _converterFactory = converterFactory ?? throw new ArgumentNullException(nameof(converterFactory));
    }

    public async Task<IReadOnlyList<PlaylistMp3Conversion>> ConvertSelectedAsync(
        MediaSource playlist,
        IReadOnlySet<string> selectedVideoIds,
        string destinationDirectory,
        int bitrateKbps,
        CancellationToken cancellationToken = default,
        IProgress<PlaylistMp3Progress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        ArgumentNullException.ThrowIfNull(selectedVideoIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        if (playlist.Kind != MediaSourceKind.Playlist ||
            !YoutubeSourceParser.IsValidPlaylistId(playlist.Id))
        {
            throw new ArgumentException("La source doit désigner une playlist YouTube valide.", nameof(playlist));
        }

        if (selectedVideoIds.Count == 0 ||
            selectedVideoIds.Any(id => !YoutubeSourceParser.IsValidVideoId(id)))
        {
            throw new ArgumentException("Sélectionnez au moins une vidéo avec un identifiant valide.", nameof(selectedVideoIds));
        }

        var conversions = new List<PlaylistMp3Conversion>();
        var foundVideoIds = new HashSet<string>(StringComparer.Ordinal);
        var playlistIndex = 0;
        await foreach (var video in _catalog.GetPlaylistVideosAsync(playlist, cancellationToken)
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            playlistIndex++;
            if (!selectedVideoIds.Contains(video.Id))
            {
                continue;
            }

            foundVideoIds.Add(video.Id);
            progress?.Report(new PlaylistMp3Progress(
                video, conversions.Count, selectedVideoIds.Count, "Téléchargement et conversion…"));
            var conversion = await ConvertOneAsync(
                video,
                playlistIndex,
                destinationDirectory,
                bitrateKbps,
                cancellationToken).ConfigureAwait(false);
            conversions.Add(conversion);
            progress?.Report(new PlaylistMp3Progress(
                video,
                conversions.Count,
                selectedVideoIds.Count,
                conversion.Succeeded ? "Terminé" : "Échec",
                conversion.FilePath,
                conversion.Error));
        }

        var missingSelections = selectedVideoIds.Except(foundVideoIds, StringComparer.Ordinal).ToArray();
        if (missingSelections.Length > 0)
        {
            throw new InvalidOperationException(
                $"{missingSelections.Length} vidéo(s) sélectionnée(s) ne figurent plus dans la playlist.");
        }

        return conversions;
    }

    private async Task<PlaylistMp3Conversion> ConvertOneAsync(
        MediaItem video,
        int playlistIndex,
        string destinationDirectory,
        int bitrateKbps,
        CancellationToken cancellationToken)
    {
        var temporaryAudioPath = Path.Combine(
            Path.GetTempPath(),
            $"HyperFetch.Media.{Guid.NewGuid():N}.audio");
        try
        {
            await _downloader.DownloadAudioAsync(video, temporaryAudioPath, cancellationToken)
                .ConfigureAwait(false);
            var filePath = await _converterFactory().ConvertAsync(
                temporaryAudioPath,
                destinationDirectory,
                $"{playlistIndex:000} - {video.Title}",
                video.Artist,
                bitrateKbps,
                cancellationToken).ConfigureAwait(false);
            return new PlaylistMp3Conversion(video, filePath, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return new PlaylistMp3Conversion(video, null, exception);
        }
        finally
        {
            if (File.Exists(temporaryAudioPath))
            {
                File.Delete(temporaryAudioPath);
            }
        }
    }
}

using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace HyperFetch.UI.ViewModels;

public partial class MediaDownloadViewModel : ObservableObject
{
    private static readonly int[] Mp3BitratesKbps = [128, 256];
    private readonly IMediaCatalog _mediaCatalog;
    private readonly IDownloadService _downloadService;
    private readonly IYoutubeVideoStreamProvider _videoStreamProvider;
    private readonly IYoutubeSelectedAudioStreamProvider _audioStreamProvider;
    private readonly IFfmpegProcessRunner _ffmpegProcessRunner;
    private readonly ILogger<MediaDownloadViewModel> _logger;
    private MediaStreamOption? _videoAudioStream;
    private YtDlpMediaDownloader? _ytDlpDownloader;
    private bool _isGenericMedia;
    private YtDlpMediaInfo? _ytDlpMedia;
    private MediaSource? _currentPlaylist;
    private CancellationTokenSource? _playlistDownloadCancellation;
    private int _completedPlaylistVideos;

    public MediaDownloadViewModel(
        IMediaCatalog mediaCatalog,
        IDownloadService downloadService,
        IYoutubeVideoStreamProvider videoStreamProvider,
        IYoutubeSelectedAudioStreamProvider audioStreamProvider,
        IFfmpegProcessRunner ffmpegProcessRunner,
        ILogger<MediaDownloadViewModel> logger)
    {
        _mediaCatalog = mediaCatalog;
        _downloadService = downloadService;
        _videoStreamProvider = videoStreamProvider;
        _audioStreamProvider = audioStreamProvider;
        _ffmpegProcessRunner = ffmpegProcessRunner;
        _logger = logger;
        DestinationDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "HyperFetch",
            "Media");
    }

    public ObservableCollection<MediaStreamChoiceViewModel> AudioChoices { get; } = [];
    public ObservableCollection<MediaStreamChoiceViewModel> VideoChoices { get; } = [];
    public ObservableCollection<PlaylistVideoViewModel> PlaylistVideos { get; } = [];

    [ObservableProperty]
    private string mediaUrl = string.Empty;

    [ObservableProperty]
    private string destinationDirectory = string.Empty;

    [ObservableProperty]
    private MediaItem? currentVideo;

    [ObservableProperty]
    private MediaStreamChoiceViewModel? selectedAudioChoice;

    [ObservableProperty]
    private MediaStreamChoiceViewModel? selectedVideoChoice;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private bool isPlaylistMode;

    [ObservableProperty]
    private int playlistBitrateKbps = 192;

    [ObservableProperty]
    private double playlistProgress;

    [ObservableProperty]
    private string playlistName = string.Empty;

    [ObservableProperty]
    private string mediaStatus = "Collez un lien YouTube, Facebook ou TikTok pour afficher les options disponibles.";

    public bool IsVideoMode => !IsPlaylistMode;

    public string LoadButtonLabel => IsPlaylistUrl(MediaUrl) ? "Charger la playlist" : "Charger la vidéo";

    public IReadOnlyList<int> PlaylistBitrates => [128, 192, 256, 320];

    public int SelectedPlaylistVideoCount => PlaylistVideos.Count(video => video.IsSelected);

    public string DurationText => CurrentVideo?.Duration is { } duration
        ? duration.ToString(@"hh\:mm\:ss")
        : "Durée inconnue";

    partial void OnCurrentVideoChanged(MediaItem? value)
    {
        OnPropertyChanged(nameof(DurationText));
        DownloadSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        LoadVideoCommand.NotifyCanExecuteChanged();
        DownloadSelectedCommand.NotifyCanExecuteChanged();
        CancelPlaylistDownloadCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsPlaylistModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsVideoMode));
        OnPropertyChanged(nameof(LoadButtonLabel));
        DownloadSelectedCommand.NotifyCanExecuteChanged();
    }

    partial void OnPlaylistBitrateKbpsChanged(int value)
    {
        if (value is not (128 or 192 or 256 or 320))
        {
            PlaylistBitrateKbps = 192;
        }
    }

    private void OnPlaylistVideoPropertyChanged(
        object? sender,
        System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaylistVideoViewModel.IsSelected))
        {
            OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
            DownloadSelectedCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadVideo))]
    private async Task LoadVideoAsync()
    {
        IsBusy = true;
        AudioChoices.Clear();
        VideoChoices.Clear();
        CurrentVideo = null;
        SelectedAudioChoice = null;
        SelectedVideoChoice = null;
        _videoAudioStream = null;
        _currentPlaylist = null;
        PlaylistVideos.Clear();
        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        IsPlaylistMode = false;
        PlaylistProgress = 0;
        PlaylistName = string.Empty;
        MediaStatus = "Chargement des informations et des qualités disponibles…";

        try
        {
            var youtubeSource = IsYoutubeUrl(MediaUrl)
                ? YoutubeSourceParser.Parse(MediaUrl)
                : null;
            if (youtubeSource?.Kind == MediaSourceKind.Playlist)
            {
                await LoadPlaylistAsync(youtubeSource);
                return;
            }

            if (!IsYoutubeUrl(MediaUrl))
            {
                _isGenericMedia = true;
                _ytDlpDownloader ??= new YtDlpMediaDownloader(AppContext.BaseDirectory);
                _ytDlpMedia = await _ytDlpDownloader.GetInfoAsync(MediaUrl);
                LoadGenericChoices(_ytDlpMedia);
                CurrentVideo = new MediaItem(
                    Guid.NewGuid().ToString("N"),
                    _ytDlpMedia.Title,
                    _ytDlpMedia.Artist ?? "Source externe",
                    _ytDlpMedia.Duration,
                    _ytDlpMedia.ThumbnailUrl);
                MediaStatus = "Média prêt : choisissez une qualité puis téléchargez.";
                return;
            }

            var source = YoutubeSourceParser.Parse(MediaUrl);
            if (source.Kind != MediaSourceKind.Video)
            {
                throw new ArgumentException("Cette vue attend le lien d’une vidéo, pas celui d’une playlist.");
            }
            _isGenericMedia = false;
            var mediaSource = new MediaSource(source.Id, source.Kind);
            var video = await _mediaCatalog.GetVideoAsync(mediaSource);
            var streams = await _mediaCatalog.GetVideoStreamsAsync(mediaSource);
            var audioStreams = streams
                .Where(stream => stream.Kind == MediaStreamKind.AudioOnly)
                .OrderByDescending(stream => stream.BitrateBitsPerSecond)
                .ToArray();
            if (audioStreams.Length == 0)
            {
                throw new InvalidOperationException("Aucun flux audio compatible n’est disponible pour cette vidéo.");
            }

            var m4aStream = audioStreams.FirstOrDefault(IsM4aStream);
            var mp3SourceStream = m4aStream ?? audioStreams[0];
            var durationSeconds = video.Duration?.TotalSeconds ?? 0;
            foreach (var bitrate in Mp3BitratesKbps)
            {
                if (bitrate == 256 && m4aStream is not null)
                {
                    AudioChoices.Add(new MediaStreamChoiceViewModel(
                        m4aStream,
                        "M4A",
                        null,
                        m4aStream.SizeBytes,
                        $"{m4aStream.BitrateBitsPerSecond / 1000} kbit/s"));
                }

                var estimatedBytes = EstimateSize(durationSeconds, bitrate * 1000L);
                AudioChoices.Add(new MediaStreamChoiceViewModel(
                    mp3SourceStream,
                    "MP3",
                    bitrate,
                    estimatedBytes,
                    $"{bitrate} kbit/s"));
            }

            _videoAudioStream = audioStreams.FirstOrDefault(IsMp4AudioStream);
            if (_videoAudioStream is not null)
            {
                var videoStreams = streams
                    .Where(stream =>
                        stream.Kind == MediaStreamKind.VideoOnly &&
                        stream.Container.Equals("mp4", StringComparison.OrdinalIgnoreCase) &&
                        IsMp4VideoCodec(stream.Codec))
                    .OrderBy(stream => stream.Height ?? 0)
                    .ThenBy(stream => stream.BitrateBitsPerSecond)
                    .ToArray();

                foreach (var stream in videoStreams)
                {
                    var estimate = durationSeconds > 0
                        ? EstimateSize(durationSeconds, stream.BitrateBitsPerSecond + _videoAudioStream.BitrateBitsPerSecond)
                        : stream.SizeBytes + _videoAudioStream.SizeBytes;
                    var quality = stream.Height is { } height ? $"{height}p" : stream.Quality ?? "Vidéo";
                    VideoChoices.Add(new MediaStreamChoiceViewModel(
                        stream,
                        "MP4",
                        null,
                        estimate,
                        quality));
                }
            }

            if (VideoChoices.Count == 0)
            {
                MediaStatus = "La vidéo est prête, mais aucun flux MP4 compatible n’a été trouvé. L’audio reste disponible.";
            }
            else
            {
                SelectedVideoChoice = VideoChoices
                    .OrderBy(choice => Math.Abs((choice.Stream.Height ?? 360) - 360))
                    .First();
                SelectVideoChoice(SelectedVideoChoice);
                MediaStatus = "Vidéo prête : choisissez la qualité audio et vidéo, puis téléchargez.";
            }

            SelectedAudioChoice = AudioChoices.FirstOrDefault(choice => choice.Format == "MP3")
                ?? AudioChoices.FirstOrDefault();
            SelectAudioChoice(SelectedAudioChoice);
            CurrentVideo = video;
        }
        catch (Exception exception)
        {
            if (IsYoutubeUrl(MediaUrl) &&
                !IsPlaylistUrl(MediaUrl) &&
                exception is not ArgumentException)
            {
                try
                {
                    _isGenericMedia = true;
                    _ytDlpDownloader ??= new YtDlpMediaDownloader(AppContext.BaseDirectory);
                    _ytDlpMedia = await _ytDlpDownloader.GetInfoAsync(MediaUrl);
                    LoadGenericChoices(_ytDlpMedia);
                    CurrentVideo = new MediaItem(
                        Guid.NewGuid().ToString("N"),
                        _ytDlpMedia.Title,
                        _ytDlpMedia.Artist ?? "YouTube",
                        _ytDlpMedia.Duration,
                        _ytDlpMedia.ThumbnailUrl);
                    MediaStatus = "Média chargé via le moteur universel : choisissez une qualité puis téléchargez.";
                    return;
                }
                catch (Exception fallbackException)
                {
                    _logger.LogWarning(fallbackException, "Could not load YouTube media with yt-dlp fallback");
                    MediaStatus = $"Impossible de charger cette vidéo : {fallbackException.Message}";
                    return;
                }
            }

            MediaStatus = $"Impossible de charger cette vidéo : {exception.Message}";
            _logger.LogWarning(exception, "Could not load YouTube media options");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadPlaylistAsync(MediaSource source)
    {
        IsPlaylistMode = true;
        _isGenericMedia = false;
        _currentPlaylist = source;
        MediaStatus = "Récupération des vidéos de la playlist…";

        var index = 0;
        var videoIds = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var video in _mediaCatalog.GetPlaylistVideosAsync(source)
                           .WithCancellation(CancellationToken.None))
        {
            if (!videoIds.Add(video.Id))
            {
                continue;
            }

            index++;
            var item = new PlaylistVideoViewModel(video, index);
            item.PropertyChanged += OnPlaylistVideoPropertyChanged;
            PlaylistVideos.Add(item);
            MediaStatus = $"{index} vidéo(s) trouvée(s)…";
        }

        if (PlaylistVideos.Count == 0)
        {
            throw new InvalidOperationException("Cette playlist ne contient aucune vidéo accessible.");
        }

        PlaylistName = $"Playlist — {PlaylistVideos.Count} vidéo(s)";
        CurrentVideo = new MediaItem(source.Id, PlaylistName, "YouTube", null, null);
        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        MediaStatus = $"{PlaylistVideos.Count} vidéo(s) chargée(s). Choisissez celles à convertir en MP3.";
    }

    [RelayCommand]
    private void SelectAudioChoice(MediaStreamChoiceViewModel? choice)
    {
        foreach (var item in AudioChoices)
        {
            item.IsSelected = item == choice;
        }

        SelectedAudioChoice = choice;
    }

    [RelayCommand]
    private void SelectVideoChoice(MediaStreamChoiceViewModel? choice)
    {
        foreach (var item in VideoChoices)
        {
            item.IsSelected = item == choice;
        }

        SelectedVideoChoice = choice;
    }

    [RelayCommand]
    private void SelectAllPlaylistVideos()
    {
        foreach (var video in PlaylistVideos)
        {
            video.IsSelected = true;
        }
    }

    [RelayCommand]
    private void DeselectAllPlaylistVideos()
    {
        foreach (var video in PlaylistVideos)
        {
            video.IsSelected = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelPlaylistDownload))]
    private void CancelPlaylistDownload() => _playlistDownloadCancellation?.Cancel();

    private void LoadGenericChoices(YtDlpMediaInfo media)
    {
        var audioFormats = media.Formats
            .Where(format =>
                !string.IsNullOrEmpty(format.Acodec) &&
                format.Acodec != "none" &&
                (string.IsNullOrEmpty(format.Vcodec) || format.Vcodec == "none"))
            .OrderByDescending(format => format.BitrateBitsPerSecond)
            .ToArray();
        var bestAudio = audioFormats.FirstOrDefault();
        if (bestAudio is not null)
        {
            AudioChoices.Add(new MediaStreamChoiceViewModel(
                new MediaStreamOption(
                    bestAudio.Id,
                    MediaStreamKind.AudioOnly,
                    "mp3",
                    bestAudio.Acodec ?? "audio",
                    bestAudio.BitrateBitsPerSecond,
                    bestAudio.SizeBytes,
                    "MP3",
                    null,
                    null),
                "MP3",
                null,
                bestAudio.SizeBytes,
                "Meilleure qualité audio"));
        }

        var videoFormats = media.Formats
            .Where(format =>
                !string.IsNullOrEmpty(format.Vcodec) &&
                format.Vcodec != "none" &&
                format.Height is > 0)
            .GroupBy(format => format.Height)
            .Select(group => group
                .OrderByDescending(format => format.BitrateBitsPerSecond)
                .First())
            .OrderByDescending(format => format.Height)
            .ToArray();
        foreach (var format in videoFormats)
        {
            VideoChoices.Add(new MediaStreamChoiceViewModel(
                new MediaStreamOption(
                    format.Id,
                    MediaStreamKind.VideoOnly,
                    "mp4",
                    format.Vcodec ?? "video",
                    format.BitrateBitsPerSecond,
                    format.SizeBytes,
                    $"{format.Height}p",
                    null,
                    format.Height),
                "MP4",
                null,
                format.SizeBytes,
                $"{format.Height}p"));
        }

        SelectedAudioChoice = AudioChoices.FirstOrDefault();
        SelectedVideoChoice = VideoChoices
            .OrderBy(choice => Math.Abs((choice.Stream.Height ?? 360) - 360))
            .FirstOrDefault();
        if (SelectedAudioChoice is not null)
        {
            SelectAudioChoice(SelectedAudioChoice);
        }
        if (SelectedVideoChoice is not null)
        {
            SelectVideoChoice(SelectedVideoChoice);
        }
    }

    private static bool IsYoutubeUrl(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("www.youtube.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("m.youtube.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPlaylistUrl(string value)
    {
        if (!IsYoutubeUrl(value))
        {
            return false;
        }

        try
        {
            return YoutubeSourceParser.Parse(value).Kind == MediaSourceKind.Playlist;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [RelayCommand]
    private void BrowseDestination()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choisir le dossier de destination",
            InitialDirectory = Directory.Exists(DestinationDirectory)
                ? DestinationDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            DestinationDirectory = dialog.FolderName;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownloadSelected))]
    private async Task DownloadSelectedAsync()
    {
        if (CurrentVideo is null)
        {
            return;
        }

        IsBusy = true;
        var completedFiles = new List<string>();
        try
        {
            Directory.CreateDirectory(DestinationDirectory);

            if (IsPlaylistMode)
            {
                await DownloadPlaylistAsync();
                return;
            }

            if (_isGenericMedia && _ytDlpDownloader is not null)
            {
                if (SelectedAudioChoice is { } genericAudio)
                {
                    MediaStatus = "Téléchargement de l’audio…";
                    completedFiles.Add(await _ytDlpDownloader.DownloadAsync(
                        MediaUrl,
                        genericAudio.Stream.Id,
                        true,
                        DestinationDirectory));
                }

                if (SelectedVideoChoice is { } genericVideo)
                {
                    MediaStatus = "Téléchargement de la vidéo…";
                    completedFiles.Add(await _ytDlpDownloader.DownloadAsync(
                        MediaUrl,
                        genericVideo.Stream.Id,
                        false,
                        DestinationDirectory));
                }

                MediaStatus = $"Téléchargement terminé : {string.Join(", ", completedFiles.Select(Path.GetFileName))}";
                return;
            }

            if (SelectedAudioChoice is { } audioChoice)
            {
                MediaStatus = $"Téléchargement de l’audio {audioChoice.Format}…";
                var audioService = new YoutubeAudioDownloadService(
                    _downloadService,
                    _audioStreamProvider,
                    _ffmpegProcessRunner,
                    () => FfmpegLocator.FindExecutable(AppContext.BaseDirectory));
                completedFiles.Add(await audioService.DownloadAsync(
                    CurrentVideo,
                    audioChoice.Stream,
                    DestinationDirectory,
                    audioChoice.Format,
                    audioChoice.BitrateKbps));
            }

            if (SelectedVideoChoice is { } videoChoice && _videoAudioStream is not null)
            {
                MediaStatus = $"Téléchargement de la vidéo {videoChoice.Quality}…";
                var merger = new FfmpegVideoMerger(
                    FfmpegLocator.FindExecutable(AppContext.BaseDirectory),
                    _ffmpegProcessRunner);
                var videoService = new YoutubeVideoDownloadService(
                    _downloadService,
                    _videoStreamProvider,
                    merger);
                completedFiles.Add(await videoService.DownloadAsync(
                    CurrentVideo,
                    videoChoice.Stream,
                    _videoAudioStream,
                    DestinationDirectory,
                    "mp4"));
            }

            MediaStatus = $"Téléchargement terminé : {string.Join(", ", completedFiles.Select(Path.GetFileName))}";
        }
        catch (Exception exception)
        {
            MediaStatus = completedFiles.Count > 0
                ? $"Téléchargement partiel. Fichier(s) créé(s) : {string.Join(", ", completedFiles.Select(Path.GetFileName))}. Erreur : {exception.Message}"
                : $"Échec du téléchargement : {exception.Message}";
            _logger.LogError(exception, "Could not download selected YouTube media");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task DownloadPlaylistAsync()
    {
        var selectedVideos = PlaylistVideos.Where(video => video.IsSelected).ToArray();
        if (_currentPlaylist is null || selectedVideos.Length == 0)
        {
            MediaStatus = "Sélectionnez au moins une vidéo de la playlist.";
            return;
        }

        var ffmpegPath = FfmpegLocator.FindExecutable(AppContext.BaseDirectory);
        var playlistService = new PlaylistMp3Service(
            _mediaCatalog,
            new YoutubeExplodePlaylistAudioDownloader(_downloadService),
            new FfmpegMp3Converter(ffmpegPath, _ffmpegProcessRunner));
        using var cancellation = new CancellationTokenSource();
        _playlistDownloadCancellation = cancellation;
        CancelPlaylistDownloadCommand.NotifyCanExecuteChanged();
        _completedPlaylistVideos = 0;
        PlaylistProgress = 0;
        foreach (var video in selectedVideos)
        {
            video.Status = "En attente";
            video.FilePath = null;
            video.Error = null;
        }

        var selectedIds = selectedVideos
            .Select(video => video.Video.Id)
            .ToHashSet(StringComparer.Ordinal);
        var progress = new Progress<PlaylistMp3Progress>(UpdatePlaylistProgress);
        MediaStatus = $"Préparation de {selectedVideos.Length} fichier(s) MP3…";

        try
        {
            var results = await playlistService.ConvertSelectedAsync(
                _currentPlaylist,
                selectedIds,
                DestinationDirectory,
                PlaylistBitrateKbps,
                cancellation.Token,
                progress);
            var succeeded = results.Count(result => result.Succeeded);
            var failed = results.Count - succeeded;
            foreach (var result in results.Where(result => !result.Succeeded))
            {
                _logger.LogWarning(
                    result.Error,
                    "Could not download playlist video {VideoId}: {Title}",
                    result.Video.Id,
                    result.Video.Title);
            }

            PlaylistProgress = 100;
            MediaStatus = failed == 0
                ? $"Terminé : {succeeded} fichier(s) MP3 créé(s) dans « {DestinationDirectory} »."
                : $"Téléchargement partiel : {succeeded} réussi(s), {failed} en échec. Consultez l’état de chaque vidéo.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            foreach (var video in selectedVideos.Where(video =>
                         video.Status is "En attente" or "Téléchargement / conversion…"))
            {
                video.Status = "Annulé";
            }

            MediaStatus = $"Téléchargement annulé après {_completedPlaylistVideos} vidéo(s) traitée(s).";
        }
        catch (Exception exception)
        {
            MediaStatus = $"Échec du téléchargement de la playlist : {exception.Message}";
            _logger.LogError(exception, "Could not download YouTube playlist {PlaylistId}", _currentPlaylist.Id);
        }
        finally
        {
            _playlistDownloadCancellation = null;
            CancelPlaylistDownloadCommand.NotifyCanExecuteChanged();
        }

        void UpdatePlaylistProgress(PlaylistMp3Progress report)
        {
            foreach (var item in selectedVideos.Where(item => item.Video.Id == report.Video.Id))
            {
                item.Status = report.State switch
                {
                    PlaylistMp3ProgressState.Downloading => "Téléchargement / conversion…",
                    PlaylistMp3ProgressState.Completed => "Terminé",
                    PlaylistMp3ProgressState.Failed => "Échec",
                    _ => item.Status
                };
                item.FilePath = report.FilePath;
                item.Error = report.Error?.Message;
            }

            if (report.State is PlaylistMp3ProgressState.Completed or PlaylistMp3ProgressState.Failed)
            {
                _completedPlaylistVideos = report.CompletedCount;
                PlaylistProgress = report.TotalCount == 0
                    ? 0
                    : report.CompletedCount * 100d / report.TotalCount;
            }
        }
    }

    private bool CanLoadVideo() => !IsBusy && !string.IsNullOrWhiteSpace(MediaUrl);

    private bool CanDownloadSelected() =>
        !IsBusy &&
        CurrentVideo is not null &&
        (IsPlaylistMode
            ? SelectedPlaylistVideoCount > 0
            : SelectedAudioChoice is not null ||
              (SelectedVideoChoice is not null && (_videoAudioStream is not null || _isGenericMedia))) &&
        !string.IsNullOrWhiteSpace(DestinationDirectory);

    private bool CanCancelPlaylistDownload() =>
        IsBusy && IsPlaylistMode && _playlistDownloadCancellation is not null;

    partial void OnMediaUrlChanged(string value)
    {
        LoadVideoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(LoadButtonLabel));
        if (CurrentVideo is not null)
        {
            CurrentVideo = null;
            AudioChoices.Clear();
            VideoChoices.Clear();
            SelectedAudioChoice = null;
            SelectedVideoChoice = null;
            _videoAudioStream = null;
        }

        _currentPlaylist = null;
        PlaylistVideos.Clear();
        IsPlaylistMode = false;
        PlaylistProgress = 0;
        PlaylistName = string.Empty;
        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        MediaStatus = "Le lien a changé. Rechargez la vidéo ou la playlist pour afficher ses options.";
    }

    partial void OnSelectedAudioChoiceChanged(MediaStreamChoiceViewModel? value) =>
        DownloadSelectedCommand.NotifyCanExecuteChanged();

    partial void OnSelectedVideoChoiceChanged(MediaStreamChoiceViewModel? value) =>
        DownloadSelectedCommand.NotifyCanExecuteChanged();

    partial void OnDestinationDirectoryChanged(string value) =>
        DownloadSelectedCommand.NotifyCanExecuteChanged();

    private static bool IsM4aStream(MediaStreamOption stream) =>
        stream.Container.Equals("m4a", StringComparison.OrdinalIgnoreCase) ||
        stream.Codec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase);

    private static bool IsMp4AudioStream(MediaStreamOption stream) =>
        IsM4aStream(stream) || stream.Codec.StartsWith("aac", StringComparison.OrdinalIgnoreCase);

    private static bool IsMp4VideoCodec(string codec) =>
        codec.StartsWith("avc1", StringComparison.OrdinalIgnoreCase) ||
        codec.StartsWith("av01", StringComparison.OrdinalIgnoreCase);

    private static long EstimateSize(double durationSeconds, long bitrateBitsPerSecond)
    {
        if (durationSeconds <= 0 || bitrateBitsPerSecond <= 0)
        {
            return 0;
        }

        return (long)(durationSeconds * bitrateBitsPerSecond / 8);
    }
}

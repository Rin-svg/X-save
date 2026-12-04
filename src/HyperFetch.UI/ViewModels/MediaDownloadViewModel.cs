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
    private readonly PlaylistMp3Service _playlistMp3Service;
    private readonly ILogger<MediaDownloadViewModel> _logger;
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource? _playlistCancellation;
    private MediaStreamOption? _videoAudioStream;
    private YtDlpMediaDownloader? _ytDlpDownloader;
    private bool _isGenericMedia;
    private YtDlpMediaInfo? _ytDlpMedia;

    public MediaDownloadViewModel(
        IMediaCatalog mediaCatalog,
        IDownloadService downloadService,
        IYoutubeVideoStreamProvider videoStreamProvider,
        IYoutubeSelectedAudioStreamProvider audioStreamProvider,
        IFfmpegProcessRunner ffmpegProcessRunner,
        PlaylistMp3Service playlistMp3Service,
        ILogger<MediaDownloadViewModel> logger)
    {
        _mediaCatalog = mediaCatalog;
        _downloadService = downloadService;
        _videoStreamProvider = videoStreamProvider;
        _audioStreamProvider = audioStreamProvider;
        _ffmpegProcessRunner = ffmpegProcessRunner;
        _playlistMp3Service = playlistMp3Service;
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
    public bool IsAudioChoicesEnabled => SelectedVideoChoice is null;
    public bool IsVideoChoicesEnabled => SelectedAudioChoice is null;
    public int SelectedPlaylistVideoCount => PlaylistVideos.Count(video => video.IsSelected);
    public bool IsPlaylistMode { get; private set; }
    public bool IsVideoMode => !IsPlaylistMode;
    public bool IsPlaylistProgressVisible => IsPlaylistMode && IsBusy;
    public bool IsSelectAllPlaylistVideos => PlaylistVideos.Count > 0 &&
                                               PlaylistVideos.All(video => video.IsSelected);
    public IReadOnlyList<int> PlaylistBitrates { get; } = [128, 192, 256, 320];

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
    private int selectedPlaylistBitrate = 192;

    [ObservableProperty]
    private double playlistProgressPercent;

    [ObservableProperty]
    private bool isPlaylistProgressIndeterminate;

    [ObservableProperty]
    private string playlistProgressText = string.Empty;

    [ObservableProperty]
    private string mediaStatus = "Collez un lien YouTube, Facebook ou TikTok pour afficher les options disponibles.";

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
        OnPropertyChanged(nameof(IsPlaylistProgressVisible));
        LoadVideoCommand.NotifyCanExecuteChanged();
        DownloadSelectedCommand.NotifyCanExecuteChanged();
        DownloadPlaylistCommand.NotifyCanExecuteChanged();
        CancelPlaylistCommand.NotifyCanExecuteChanged();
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
        IsPlaylistMode = false;
        OnPropertyChanged(nameof(IsPlaylistMode));
        OnPropertyChanged(nameof(IsVideoMode));
        PlaylistVideos.Clear();
        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        OnPropertyChanged(nameof(IsSelectAllPlaylistVideos));
        MediaStatus = "Chargement des informations et des qualités disponibles…";
        var isPlaylist = false;

        try
        {
            if (IsYoutubeUrl(MediaUrl))
            {
                var parsedSource = YoutubeSourceParser.Parse(MediaUrl);
                isPlaylist = parsedSource.Kind == MediaSourceKind.Playlist;
                if (isPlaylist)
                {
                    await LoadPlaylistAsync(parsedSource);
                    return;
                }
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
                MediaStatus = "Vidéo prête : choisissez une qualité audio ou vidéo, puis téléchargez.";
            }

            CurrentVideo = video;
        }
        catch (Exception exception)
        {
            if (IsYoutubeUrl(MediaUrl) &&
                !isPlaylist &&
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

    private async Task LoadPlaylistAsync(MediaSource playlist)
    {
        MediaStatus = "Chargement de la playlist YouTube…";
        await foreach (var video in _mediaCatalog.GetPlaylistVideosAsync(playlist, _shutdown.Token)
            .WithCancellation(_shutdown.Token))
        {
            var item = new PlaylistVideoViewModel(video);
            item.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(PlaylistVideoViewModel.IsSelected))
                {
                    OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
                    OnPropertyChanged(nameof(IsSelectAllPlaylistVideos));
                    DownloadPlaylistCommand.NotifyCanExecuteChanged();
                }
            };
            PlaylistVideos.Add(item);
        }

        if (PlaylistVideos.Count == 0)
        {
            throw new InvalidOperationException("Cette playlist ne contient aucune vidéo accessible.");
        }

        IsPlaylistMode = true;
        OnPropertyChanged(nameof(IsPlaylistMode));
        OnPropertyChanged(nameof(IsVideoMode));
        OnPropertyChanged(nameof(IsPlaylistProgressVisible));
        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        OnPropertyChanged(nameof(IsSelectAllPlaylistVideos));
        MediaStatus = $"{PlaylistVideos.Count} vidéo(s) chargée(s). Décochez celles à exclure, puis téléchargez en MP3.";
    }

    [RelayCommand]
    private void SelectAllPlaylistVideos()
    {
        foreach (var video in PlaylistVideos)
        {
            video.IsSelected = true;
        }

        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        OnPropertyChanged(nameof(IsSelectAllPlaylistVideos));
        DownloadPlaylistCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void DeselectAllPlaylistVideos()
    {
        foreach (var video in PlaylistVideos)
        {
            video.IsSelected = false;
        }

        OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
        OnPropertyChanged(nameof(IsSelectAllPlaylistVideos));
        DownloadPlaylistCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanDownloadPlaylist))]
    private async Task DownloadPlaylistAsync()
    {
        var selectedVideos = PlaylistVideos.Where(video => video.IsSelected).ToArray();
        if (selectedVideos.Length == 0)
        {
            return;
        }

        var playlist = YoutubeSourceParser.Parse(MediaUrl);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _playlistCancellation = cancellation;
        IsBusy = true;
        var completed = 0;
        var total = selectedVideos.Length;
        PlaylistProgressPercent = 0;
        IsPlaylistProgressIndeterminate = true;
        PlaylistProgressText = $"Préparation de {total} piste(s)…";
        try
        {
            Directory.CreateDirectory(DestinationDirectory);
            var progress = new Progress<PlaylistMp3Progress>(update =>
            {
                var item = PlaylistVideos.FirstOrDefault(video => video.Video.Id == update.Video.Id);
                if (item is not null)
                {
                    item.Status = update.Status;
                    item.FilePath = update.FilePath ?? item.FilePath;
                    item.Error = update.Error?.Message ?? string.Empty;
                }

                if (update.Status is "Terminé" or "Échec")
                {
                    completed = update.Completed;
                }

                var trackProgress = update.TotalBytes is > 0
                    ? Math.Clamp((double)update.BytesReceived / update.TotalBytes.Value, 0, 1)
                    : 0;
                PlaylistProgressPercent = Math.Clamp(
                    (update.Completed + trackProgress) / update.Total * 100,
                    0,
                    100);
                IsPlaylistProgressIndeterminate =
                    update.Status == "Conversion" ||
                    (update.Status == "Téléchargement" && update.TotalBytes is not > 0);
                var trackNumber = Math.Min(update.Completed + 1, update.Total);
                PlaylistProgressText = update.Status switch
                {
                    "Téléchargement" when update.TotalBytes is > 0 =>
                        $"Piste {trackNumber}/{update.Total} · {FormatBytes(update.BytesReceived)} / {FormatBytes(update.TotalBytes.Value)}",
                    "Téléchargement" =>
                        $"Piste {trackNumber}/{update.Total} · téléchargé {FormatBytes(update.BytesReceived)}",
                    "Conversion" =>
                        $"Piste {trackNumber}/{update.Total} · conversion MP3…",
                    _ => $"Piste {update.Completed}/{update.Total} · {update.Status}"
                };
                MediaStatus = $"Playlist : {update.Completed}/{update.Total} terminée(s) — {update.Video.Title} : {update.Status}";
            });
            var results = await _playlistMp3Service.ConvertSelectedAsync(
                playlist,
                selectedVideos.Select(video => video.Video.Id).ToHashSet(StringComparer.Ordinal),
                DestinationDirectory,
                SelectedPlaylistBitrate,
                cancellation.Token,
                progress);
            var successes = results.Count(result => result.Succeeded);
            var failures = results.Count - successes;
            PlaylistProgressPercent = 100;
            IsPlaylistProgressIndeterminate = false;
            PlaylistProgressText = $"{results.Count}/{total} piste(s) traitée(s) · {successes} réussie(s), {failures} échec(s)";
            MediaStatus = failures == 0
                ? $"Playlist terminée : {successes} fichier(s) MP3 enregistré(s) dans {DestinationDirectory}."
                : $"Playlist terminée avec {failures} échec(s) : {successes}/{results.Count} fichier(s) MP3 créé(s). Consultez l’état de chaque vidéo.";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            MediaStatus = $"Téléchargement de la playlist annulé après {completed} vidéo(s).";
        }
        catch (Exception exception)
        {
            MediaStatus = $"Impossible de télécharger la playlist : {exception.Message}";
            _logger.LogError(exception, "Could not download YouTube playlist {Url}", MediaUrl);
        }
        finally
        {
            _playlistCancellation = null;
            IsBusy = false;
        }
    }

    private bool CanDownloadPlaylist() =>
        !IsBusy &&
        IsPlaylistMode &&
        SelectedPlaylistVideoCount > 0 &&
        !string.IsNullOrWhiteSpace(DestinationDirectory);

    [RelayCommand(CanExecute = nameof(CanCancelPlaylist))]
    private void CancelPlaylist() => _playlistCancellation?.Cancel();

    private bool CanCancelPlaylist() => IsBusy && _playlistCancellation is not null;

    private static string FormatBytes(long bytes)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To"];
        var size = Math.Max(0, (double)bytes);
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size:0.0} {units[unit]}";
    }

    [RelayCommand]
    private void SelectAudioChoice(MediaStreamChoiceViewModel? choice)
    {
        foreach (var item in AudioChoices)
        {
            item.IsSelected = item == choice;
        }

        if (choice is not null)
        {
            foreach (var item in VideoChoices)
            {
                item.IsSelected = false;
            }

            SelectedVideoChoice = null;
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

        if (choice is not null)
        {
            foreach (var item in AudioChoices)
            {
                item.IsSelected = false;
            }

            SelectedAudioChoice = null;
        }

        SelectedVideoChoice = choice;
    }

    [RelayCommand]
    private void EnableAudioChoices()
    {
        SelectedVideoChoice = null;
        foreach (var item in VideoChoices)
        {
            item.IsSelected = false;
        }
    }

    [RelayCommand]
    private void EnableVideoChoices()
    {
        SelectedAudioChoice = null;
        foreach (var item in AudioChoices)
        {
            item.IsSelected = false;
        }
    }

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

    private bool CanLoadVideo() => !IsBusy && !string.IsNullOrWhiteSpace(MediaUrl);

    private bool CanDownloadSelected() =>
        !IsBusy &&
        !IsPlaylistMode &&
        CurrentVideo is not null &&
        (SelectedAudioChoice is not null ||
         (SelectedVideoChoice is not null && _videoAudioStream is not null)) &&
        !string.IsNullOrWhiteSpace(DestinationDirectory);

    partial void OnMediaUrlChanged(string value)
    {
        LoadVideoCommand.NotifyCanExecuteChanged();
        if (CurrentVideo is not null || IsPlaylistMode)
        {
            CurrentVideo = null;
            AudioChoices.Clear();
            VideoChoices.Clear();
            SelectedAudioChoice = null;
            SelectedVideoChoice = null;
            _videoAudioStream = null;
            IsPlaylistMode = false;
            OnPropertyChanged(nameof(IsPlaylistMode));
            OnPropertyChanged(nameof(IsVideoMode));
            OnPropertyChanged(nameof(IsPlaylistProgressVisible));
            PlaylistVideos.Clear();
            OnPropertyChanged(nameof(SelectedPlaylistVideoCount));
            OnPropertyChanged(nameof(IsSelectAllPlaylistVideos));
            DownloadPlaylistCommand.NotifyCanExecuteChanged();
            CancelPlaylistCommand.NotifyCanExecuteChanged();
            MediaStatus = "Le lien a changé. Rechargez la vidéo pour afficher ses options.";
        }
    }

    partial void OnSelectedAudioChoiceChanged(MediaStreamChoiceViewModel? value) =>
        NotifySelectionChanged();

    partial void OnSelectedVideoChoiceChanged(MediaStreamChoiceViewModel? value) =>
        NotifySelectionChanged();

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(IsAudioChoicesEnabled));
        OnPropertyChanged(nameof(IsVideoChoicesEnabled));
        DownloadSelectedCommand.NotifyCanExecuteChanged();
    }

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

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Catalog;
using HyperFetch.Core.Torrents;
using HyperFetch.Downloads;
using HyperFetch.Infrastructure;
using HyperFetch.Torrents;
using Microsoft.Win32;
using Microsoft.Extensions.Logging;
using Microsoft.Data.Sqlite;
using System.Windows;
using System.Windows.Threading;

namespace HyperFetch.UI.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IDownloadService _downloadService;
    private readonly ITorrentService _torrentService;
    private readonly MediaDownloadViewModel _mediaDownload;
    private readonly HttpClient _httpClient;
    private readonly HttpDownloadOptions _httpDownloadOptions;
    private readonly IDownloadHistoryStore _historyStore;
    private readonly DownloadScheduler _downloadScheduler;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _torrentRefreshTimer;
    private readonly Channel<DownloadEntryViewModel> _queue = Channel.CreateUnbounded<DownloadEntryViewModel>();
    private readonly ConcurrentDictionary<DownloadEntryViewModel, ActiveDownload> _activeDownloads = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task[] _workers;

    public MainViewModel(
        IDownloadService downloadService,
        ITorrentService torrentService,
        MediaDownloadViewModel mediaDownload,
        ICatalogSource catalogSource,
        HttpClient httpClient,
        HttpDownloadOptions options,
        IDownloadHistoryStore historyStore,
        UserSettings settings,
        ILogger<MainViewModel> logger,
        ILoggerFactory loggerFactory)
    {
        _downloadService = downloadService;
        _torrentService = torrentService;
        _mediaDownload = mediaDownload;
        _httpClient = httpClient;
        _httpDownloadOptions = options;
        _historyStore = historyStore;
        _logger = logger;
        Settings = settings;
        Catalog = new CatalogViewModel(catalogSource, loggerFactory.CreateLogger<CatalogViewModel>(), OpenCatalogLinkAsync);
        enableDht = settings.EnableDht;
        enablePeerExchange = settings.EnablePeerExchange;
        globalMaxDownloadMegabytesPerSecond = settings.GlobalMaxDownloadMegabytesPerSecond;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _downloadScheduler = new DownloadScheduler(
            async (source, cancellationToken) =>
            {
                await _dispatcher.InvokeAsync(() => AddDownloadFromUrl(source.AbsoluteUri));
            },
            PauseDownloads);
        var torrentRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        torrentRefreshTimer.Tick += (_, _) => RefreshTorrents();
        torrentRefreshTimer.Start();
        _torrentRefreshTimer = torrentRefreshTimer;
        _workers = Enumerable.Range(0, options.MaxConcurrentDownloads)
            .Select(_ => Task.Run(ProcessQueueAsync))
            .ToArray();
    }

    public ObservableCollection<DownloadEntryViewModel> Downloads { get; } = [];
    public ObservableCollection<DownloadHistoryEntry> History { get; } = [];
    public ObservableCollection<TorrentSnapshot> Torrents { get; } = [];
    public ObservableCollection<TorrentFileSelectionViewModel> TorrentFiles { get; } = [];
    public MediaDownloadViewModel MediaDownload => _mediaDownload;

    public CatalogViewModel Catalog { get; }

    public UserSettings Settings { get; }

    [ObservableProperty]
    private bool enableDht;

    [ObservableProperty]
    private bool enablePeerExchange;

    [ObservableProperty]
    private int globalMaxDownloadMegabytesPerSecond;

    [ObservableProperty]
    private string historySearchText = string.Empty;

    [ObservableProperty]
    private string scheduledStart = string.Empty;

    [ObservableProperty]
    private string scheduledStop = string.Empty;

    [ObservableProperty]
    private DownloadEntryViewModel? selectedDownload;

    [ObservableProperty]
    private TorrentSnapshot? selectedTorrent;

    partial void OnSelectedTorrentChanged(TorrentSnapshot? value)
    {
        TorrentFiles.Clear();
        if (value is null)
        {
            return;
        }

        foreach (var file in value.Files)
        {
            TorrentFiles.Add(new TorrentFileSelectionViewModel(file));
        }
    }

    public async Task RefreshHistoryAsync()
    {
        try
        {
            var entries = await _historyStore.SearchAsync(HistorySearchText);
            await _dispatcher.InvokeAsync(() =>
            {
                History.Clear();
                foreach (var entry in entries)
                {
                    History.Add(entry);
                }
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            Status = $"Impossible de lire l'historique : {exception.Message}";
            _logger.LogError(exception, "Could not read download history");
        }
    }

    [RelayCommand]
    private async Task ScheduleDownloadAsync()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var source))
        {
            Status = "Saisissez une URL HTTP ou HTTPS valide.";
            return;
        }

        if (!DateTimeOffset.TryParse(ScheduledStart, out var start))
        {
            Status = "Heure de début invalide.";
            return;
        }

        DateTimeOffset? stop = null;
        if (!string.IsNullOrWhiteSpace(ScheduledStop))
        {
            if (!DateTimeOffset.TryParse(ScheduledStop, out var parsedStop))
            {
                Status = "Heure d'arrêt invalide.";
                return;
            }
            stop = parsedStop;
        }

        if (stop is not null && stop <= start)
        {
            Status = "La fin doit être postérieure au début.";
            return;
        }

        _downloadScheduler.SetSchedule(new DownloadSchedule(source, start, stop));
        Status = $"Téléchargement planifié pour {start:G}.";
    }

    public async Task RestoreTorrentsAsync()
    {
        try
        {
            await _torrentService.RestoreAsync();
            RefreshTorrents();
            if (Torrents.Count > 0)
            {
                Status = $"Reprise de {Torrents.Count} torrent(s).";
            }
        }
        catch (Exception exception)
        {
            Status = $"Impossible de restaurer les torrents : {exception.Message}";
            _logger.LogError(exception, "Could not restore torrent library");
        }
    }

    partial void OnEnableDhtChanged(bool value) => SaveTorrentNetworkOptions();

    partial void OnEnablePeerExchangeChanged(bool value) => SaveTorrentNetworkOptions();

    partial void OnGlobalMaxDownloadMegabytesPerSecondChanged(int value) => SaveDownloadLimit();

    private void SaveDownloadLimit()
    {
        Settings.GlobalMaxDownloadMegabytesPerSecond = GlobalMaxDownloadMegabytesPerSecond;
        try
        {
            Settings.Save();
            _httpDownloadOptions.GlobalMaxDownloadBytesPerSecond =
                checked((long)GlobalMaxDownloadMegabytesPerSecond * 1024 * 1024);
            _torrentService.ConfigureNetworkOptions(Settings.CreateTorrentNetworkOptions());
            Status = GlobalMaxDownloadMegabytesPerSecond == 0
                ? "Limite globale désactivée."
                : $"Limite globale réglée sur {GlobalMaxDownloadMegabytesPerSecond} Mo/s.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           ArgumentException or InvalidDataException)
        {
            Status = $"Impossible d'enregistrer la limite : {exception.Message}";
            _logger.LogError(exception, "Could not save download limit");
        }
    }

    private void SaveTorrentNetworkOptions()
    {
        Settings.EnableDht = EnableDht;
        Settings.EnablePeerExchange = EnablePeerExchange;
        try
        {
            Settings.Save();
            _torrentService.ConfigureNetworkOptions(Settings.CreateTorrentNetworkOptions());
            Status = "Réglages DHT/PEX enregistrés pour les nouveaux torrents.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = $"Impossible d'enregistrer les réglages torrent : {exception.Message}";
            _logger.LogError(exception, "Could not save torrent network settings");
        }
    }

    [RelayCommand]
    private void RefreshTorrents()
    {
        try
        {
            var selectedId = SelectedTorrent?.Id;
            var selectedFilePaths = SelectedTorrent is null
                ? null
                : TorrentFiles.Where(file => file.IsSelected).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
            Torrents.Clear();
            foreach (var torrent in _torrentService.GetTorrents())
            {
                Torrents.Add(torrent);
            }

            SelectedTorrent = Torrents.FirstOrDefault(torrent => torrent.Id == selectedId);
            if (selectedFilePaths is not null && SelectedTorrent?.Id == selectedId)
            {
                foreach (var file in TorrentFiles)
                {
                    file.IsSelected = selectedFilePaths.Contains(file.Path);
                }
            }
        }
        catch (Exception exception)
        {
            Status = $"Impossible d'actualiser les torrents : {exception.Message}";
            _logger.LogError(exception, "Could not refresh torrent list");
        }
    }

    [RelayCommand]
    private Task PauseSelectedTorrentAsync() =>
        RunTorrentActionAsync(_torrentService.PauseAsync, "Torrent mis en pause.");

    [RelayCommand]
    private Task ResumeSelectedTorrentAsync() =>
        RunTorrentActionAsync(_torrentService.ResumeAsync, "Torrent repris.");

    [RelayCommand]
    private Task StopSelectedTorrentAsync() =>
        RunTorrentActionAsync(_torrentService.StopAsync, "Torrent arrêté.");

    [RelayCommand]
    private Task VerifySelectedTorrentAsync() =>
        RunTorrentActionAsync(_torrentService.HashCheckAsync, "Vérification terminée.");

    [RelayCommand]
    private async Task ApplyTorrentFileSelectionAsync()
    {
        if (SelectedTorrent is null)
        {
            return;
        }

        try
        {
            await _torrentService.SetFileSelectionAsync(
                SelectedTorrent.Id,
                TorrentFiles.Where(file => file.IsSelected).Select(file => file.Path).ToArray());
            Status = "Sélection des fichiers appliquée.";
            RefreshTorrents();
        }
        catch (Exception exception)
        {
            Status = exception.Message;
            _logger.LogWarning(exception, "Could not change torrent file selection");
        }
    }

    [RelayCommand]
    private async Task RemoveSelectedTorrentAsync()
    {
        if (SelectedTorrent is null)
        {
            return;
        }

        var answer = MessageBox.Show(
            "Oui : supprimer aussi les données téléchargées.\nNon : conserver les données.\nAnnuler : ne rien faire.",
            "Supprimer le torrent",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel)
        {
            return;
        }

        try
        {
            await _torrentService.RemoveAsync(
                SelectedTorrent.Id,
                answer == MessageBoxResult.Yes);
            SelectedTorrent = null;
            RefreshTorrents();
            Status = "Torrent supprimé.";
        }
        catch (Exception exception)
        {
            Status = $"Suppression impossible : {exception.Message}";
            _logger.LogError(exception, "Could not remove torrent");
        }
    }

    private async Task RunTorrentActionAsync(
        Func<Guid, CancellationToken, Task> action,
        string successMessage)
    {
        if (SelectedTorrent is null)
        {
            return;
        }

        try
        {
            await action(SelectedTorrent.Id, CancellationToken.None);
            Status = successMessage;
            RefreshTorrents();
        }
        catch (Exception exception)
        {
            Status = $"Opération impossible : {exception.Message}";
            _logger.LogError(exception, "Torrent operation failed for {TorrentId}", SelectedTorrent.Id);
        }
    }

    public async Task RestoreResumableDownloadsAsync(string destinationDirectory)
    {
        try
        {
            var requests = await _downloadService.GetResumableDownloadsAsync(destinationDirectory);
            foreach (var request in requests)
            {
                var entry = new DownloadEntryViewModel(request);
                Downloads.Insert(0, entry);
                entry.Status = "En attente";
                if (!_queue.Writer.TryWrite(entry))
                {
                    entry.Status = "Échec";
                    entry.Error = "La file de téléchargements est fermée.";
                }
            }

            if (requests.Count > 0)
            {
                Status = $"Reprise de {requests.Count} téléchargement(s) interrompu(s).";
            }
        }
        catch (Exception exception) when (exception is IOException or ArgumentException)
        {
            Status = $"Impossible de restaurer les téléchargements : {exception.Message}";
            _logger.LogError(exception, "Could not restore resumable downloads from {Directory}", destinationDirectory);
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddDownloadCommand))]
    private string url = string.Empty;

    [ObservableProperty]
    private string status = "Prêt.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenMagnetCommand))]
    private string magnetUri = string.Empty;

    [ObservableProperty]
    private string torrentDestinationDirectory = GetDefaultTorrentDestination();

    private bool CanOpenMagnet() => MagnetUri.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase);

    [RelayCommand(CanExecute = nameof(CanOpenMagnet))]
    private async Task OpenMagnetAsync(CancellationToken cancellationToken)
    {
        Status = "Récupération des métadonnées du magnet…";
        try
        {
            var torrent = await _torrentService.OpenMagnetAsync(
                MagnetUri,
                TorrentDestinationDirectory,
                cancellationToken);
            Torrents.Insert(0, torrent);
            Status = "Métadonnées magnet reçues. Téléchargement démarré.";
            MagnetUri = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Ouverture du lien magnet annulée.";
        }
        catch (Exception exception)
        {
            Status = $"Torrent refusé : {exception.Message}";
            _logger.LogWarning(exception, "Could not open magnet link");
        }
    }

    [RelayCommand]
    private async Task OpenTorrentAsync(CancellationToken cancellationToken)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Fichiers torrent (*.torrent)|*.torrent",
            Multiselect = false
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await ImportTorrentFileAsync(dialog.FileName, cancellationToken);
    }

    public async Task ImportTorrentFileAsync(
        string torrentPath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var torrent = await _torrentService.OpenTorrentAsync(
                torrentPath,
                TorrentDestinationDirectory,
                cancellationToken);
            Torrents.Insert(0, torrent);
            Status = "Fichier torrent chargé.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Ouverture du torrent annulée.";
        }
        catch (Exception exception)
        {
            Status = $"Torrent refusé : {exception.Message}";
            _logger.LogWarning(exception, "Could not open torrent file {TorrentPath}", torrentPath);
        }
    }

    private static string GetDefaultTorrentDestination() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Downloads",
        "HyperFetch",
        "Torrents");

    [RelayCommand]
    private void BrowseTorrentDestination()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choisir le dossier de destination",
            InitialDirectory = Directory.Exists(TorrentDestinationDirectory)
                ? TorrentDestinationDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog() == true)
        {
            TorrentDestinationDirectory = dialog.FolderName;
        }
    }

    private bool CanAddDownload() => !string.IsNullOrWhiteSpace(Url);

    private async Task OpenCatalogLinkAsync(CatalogLink link, CancellationToken cancellationToken)
    {
        switch (link.Kind)
        {
            case CatalogLinkKind.HttpDownload:
                AddDownloadFromUrl(link.Uri.AbsoluteUri);
                break;
            case CatalogLinkKind.Magnet:
                {
                    var torrent = await _torrentService.OpenMagnetAsync(
                        link.Uri.AbsoluteUri,
                        TorrentDestinationDirectory,
                        cancellationToken);
                    Torrents.Insert(0, torrent);
                    Status = "Métadonnées magnet reçues. Téléchargement démarré.";
                    break;
                }
            case CatalogLinkKind.TorrentFile:
                await OpenCatalogTorrentFileAsync(link.Uri, cancellationToken);
                break;
            default:
                throw new InvalidOperationException("Cette entrée ne contient pas de lien de téléchargement.");
        }
    }

    private async Task OpenCatalogTorrentFileAsync(Uri torrentUri, CancellationToken cancellationToken)
    {
        var temporaryDirectory = Path.Combine(
            Path.GetTempPath(),
            $"HyperFetch.Catalog.{Guid.NewGuid():N}");
        Directory.CreateDirectory(temporaryDirectory);
        var torrentPath = Path.Combine(temporaryDirectory, "catalog.torrent");

        try
        {
            using var response = await _httpClient.GetAsync(
                torrentUri,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is not { } finalUri ||
                (finalUri.Scheme != Uri.UriSchemeHttp && finalUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidDataException("Le lien torrent redirige vers un schéma non autorisé.");
            }

            var maximumSize = TorrentPathValidator.MaximumTorrentFileSizeBytes;
            if (response.Content.Headers.ContentLength is { } contentLength &&
                (contentLength <= 0 || contentLength > maximumSize))
            {
                throw new InvalidDataException("La taille du fichier torrent dépasse la limite autorisée.");
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = new FileStream(
                torrentPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous);
            var buffer = new byte[81920];
            long totalBytes = 0;
            while (true)
            {
                var bytesRead = await responseStream.ReadAsync(buffer, cancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytes += bytesRead;
                if (totalBytes > maximumSize)
                {
                    throw new InvalidDataException("La taille du fichier torrent dépasse la limite autorisée.");
                }

                await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }

            if (totalBytes == 0)
            {
                throw new InvalidDataException("Le serveur a renvoyé un fichier torrent vide.");
            }

            await output.FlushAsync(cancellationToken);
            var torrent = await _torrentService.OpenTorrentAsync(
                torrentPath,
                TorrentDestinationDirectory,
                cancellationToken);
            Torrents.Insert(0, torrent);
            Status = "Fichier torrent chargé depuis le catalogue.";
        }
        finally
        {
            if (Directory.Exists(temporaryDirectory))
            {
                Directory.Delete(temporaryDirectory, recursive: true);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddDownload))]
    private void AddDownload()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var source))
        {
            Status = "Saisissez une URL HTTP ou HTTPS valide.";
            return;
        }

        try
        {
            var request = new DownloadRequest(source, Settings.DownloadDirectory);
            request.Validate();
            var entry = new DownloadEntryViewModel(request);
            Downloads.Insert(0, entry);
            if (!_queue.Writer.TryWrite(entry))
            {
                entry.Status = "Échec";
                entry.Error = "La file de téléchargements est fermée.";
                _logger.LogError("Could not enqueue download {Source}", source);
            }
            else
            {
                Status = "Téléchargement ajouté à la file.";
                Url = string.Empty;
            }
        }
        catch (ArgumentException exception)
        {
            Status = $"URL ou destination invalide : {exception.Message}";
        }
    }

    public void AddDownloadFromUrl(string url)
    {
        Url = url;
        AddDownload();
    }

    [RelayCommand]
    private void PauseSelectedDownload()
    {
        if (SelectedDownload is not { } download)
        {
            return;
        }

        if (_activeDownloads.TryGetValue(download, out var active))
        {
            active.Cancellation.Cancel();
        }
        else if (download.Status == "En attente")
        {
            download.Status = "En pause";
        }
    }

    [RelayCommand]
    private void ResumeSelectedDownload()
    {
        if (SelectedDownload is not { Status: "En pause" } download)
        {
            return;
        }

        download.Status = "En attente";
        if (!_queue.Writer.TryWrite(download))
        {
            download.Status = "Échec";
            download.Error = "La file de téléchargements est fermée.";
        }
    }

    [RelayCommand]
    private async Task RemoveSelectedDownloadAsync()
    {
        if (SelectedDownload is not { } download)
        {
            return;
        }

        var previousStatus = download.Status;
        var wasActive = _activeDownloads.TryGetValue(download, out var active);
        download.Status = "Suppression…";
        if (wasActive)
        {
            active!.Cancellation.Cancel();
            await active.Completion.Task;
        }

        try
        {
            await _downloadService.DiscardPartialDownloadAsync(download.Request);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            download.Status = wasActive ? "En pause" : previousStatus;
            download.Error = $"Impossible de supprimer les données partielles : {exception.Message}";
            Status = download.Error;
            _logger.LogError(exception, "Could not discard partial download for {Source}", download.Request.Source);
            return;
        }

        Downloads.Remove(download);
        SelectedDownload = null;
        Status = "Téléchargement retiré de la liste.";
    }

    [RelayCommand]
    private void PauseDownloads()
    {
        foreach (var queued in Downloads.Where(item => item.Status == "En attente"))
        {
            queued.Status = "En pause";
        }

        foreach (var active in _activeDownloads.Values)
        {
            active.Cancellation.Cancel();
        }

        Status = "Pause demandée pour les téléchargements actifs.";
    }

    [RelayCommand]
    private void ResumeDownloads()
    {
        foreach (var download in Downloads.Where(item => item.Status == "En pause"))
        {
            download.Status = "En attente";
            if (!_queue.Writer.TryWrite(download))
            {
                download.Status = "Échec";
                download.Error = "La file de téléchargements est fermée.";
            }
        }

        Status = "Reprise des téléchargements en pause.";
    }

    public async Task StopAsync()
    {
        _torrentRefreshTimer.Stop();
        _queue.Writer.TryComplete();
        _shutdown.Cancel();
        foreach (var active in _activeDownloads.Values)
        {
            active.Cancellation.Cancel();
        }

        await Task.WhenAll(_workers).ConfigureAwait(false);
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            await foreach (var download in _queue.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                if (download.Status != "En attente")
                {
                    continue;
                }

                await ProcessDownloadAsync(download, _shutdown.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
    }

    private async Task ProcessDownloadAsync(DownloadEntryViewModel download, CancellationToken shutdownToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        var activeDownload = new ActiveDownload(cancellation);
        _activeDownloads[download] = activeDownload;
        await _dispatcher.InvokeAsync(() =>
        {
            download.Status = "Téléchargement";
            download.Error = string.Empty;
        });

        var progress = new Progress<DownloadProgress>(report =>
        {
            _dispatcher.BeginInvoke(() =>
            {
                download.ReportProgress(report);
            });
        });

        try
        {
            var result = await _downloadService.DownloadAsync(
                download.Request,
                progress,
                cancellation.Token).ConfigureAwait(false);

            await _dispatcher.InvokeAsync(() =>
            {
                download.FilePath = result.FilePath;
                download.BytesReceived = result.BytesDownloaded;
                download.ProgressPercent = 100;
                download.Status = result.UsedSingleConnectionFallback
                    ? "Terminé — plages non prises en charge (connexion unique)"
                    : "Terminé";
            });
            await _historyStore.AddAsync(new DownloadHistoryEntry(
                download.Request.Source.AbsoluteUri,
                result.FilePath,
                result.BytesDownloaded,
                DateTimeOffset.Now), cancellation.Token).ConfigureAwait(false);
            await _dispatcher.InvokeAsync(() => History.Insert(0,
                new DownloadHistoryEntry(
                    download.Request.Source.AbsoluteUri,
                    result.FilePath,
                    result.BytesDownloaded,
                    DateTimeOffset.Now)));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            await _dispatcher.InvokeAsync(() => download.Status = "En pause");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                download.Status = "Échec";
                download.Error = exception.Message;
            });
            _logger.LogError(exception, "Download failed for {Source}", download.Request.Source);
        }
        catch (ArgumentException exception)
        {
            await _dispatcher.InvokeAsync(() =>
            {
                download.Status = "Échec";
                download.Error = exception.Message;
            });
            _logger.LogWarning(exception, "Invalid download request for {Source}", download.Request.Source);
        }
        finally
        {
            _activeDownloads.TryRemove(download, out _);
            activeDownload.Completion.TrySetResult();
        }
    }

    private sealed class ActiveDownload(CancellationTokenSource cancellation)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;

        public TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

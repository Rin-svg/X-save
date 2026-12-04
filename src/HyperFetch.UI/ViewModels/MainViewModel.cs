using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core;
using HyperFetch.Core.AI;
using HyperFetch.Core.Catalog;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Torrents;
using HyperFetch.Downloads;
using HyperFetch.Infrastructure;
using HyperFetch.Torrents;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;

namespace HyperFetch.UI.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IDownloadService _downloadService;
    private readonly IDownloadHistoryStore _historyStore;
    private readonly ITorrentService _torrentService;
    private readonly MediaDownloadViewModel _mediaDownload;
    private readonly LocalSharingViewModel _localSharing;
    private readonly HttpClient _httpClient;
    private readonly HttpDownloadOptions _httpDownloadOptions;
    private readonly ILocalAiService _localAi;
    private readonly DownloadScheduler _downloadScheduler;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _torrentRefreshTimer;
    private readonly DownloadPriorityQueue _queue = new();
    private readonly ConcurrentDictionary<DownloadEntryViewModel, ActiveDownload> _activeDownloads = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task[] _workers;

    public MainViewModel(
        IDownloadService downloadService,
        IDownloadHistoryStore historyStore,
        ITorrentService torrentService,
        IEnumerable<ICatalogSource> catalogSources,
        MediaDownloadViewModel mediaDownload,
        LocalSharingViewModel localSharing,
        HttpClient httpClient,
        HttpDownloadOptions options,
        ILocalAiService localAi,
        UserSettings settings,
        ILogger<MainViewModel> logger,
        ILoggerFactory loggerFactory)
    {
        _downloadService = downloadService;
        _historyStore = historyStore;
        _torrentService = torrentService;
        _mediaDownload = mediaDownload;
        _localSharing = localSharing;
        _httpClient = httpClient;
        _httpDownloadOptions = options;
        _localAi = localAi;
        _logger = logger;
        Settings = settings;
        ollamaBaseUrl = settings.OllamaBaseUrl;
        ollamaModel = settings.OllamaModel;
        downloadDirectory = settings.DownloadDirectory;
        maxConcurrentDownloadsText = settings.MaxConcurrentDownloads.ToString(CultureInfo.InvariantCulture);
        maxConnectionsText = settings.MaxConnections.ToString(CultureInfo.InvariantCulture);
        globalMaxDownloadMegabytesPerSecondText =
            settings.GlobalMaxDownloadMegabytesPerSecond.ToString(CultureInfo.InvariantCulture);
        torrentDestinationDirectory = settings.TorrentDestinationDirectory;
        Catalog = new CatalogViewModel(catalogSources, loggerFactory.CreateLogger<CatalogViewModel>(), OpenCatalogLinkAsync);
        enableDht = settings.EnableDht;
        enablePeerExchange = settings.EnablePeerExchange;
        mediaDownload.DestinationDirectory = settings.DownloadDirectory;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _downloadScheduler = new DownloadScheduler(
            async (source, cancellationToken) =>
            {
                await _dispatcher.InvokeAsync(() => AddDownloadFromUrl(source.AbsoluteUri));
            },
            () => _dispatcher.Invoke(PauseDownloads));
        var torrentRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        torrentRefreshTimer.Tick += (_, _) => RefreshTorrents();
        torrentRefreshTimer.Start();
        _torrentRefreshTimer = torrentRefreshTimer;
        _workers = Enumerable.Range(0, options.MaxConcurrentDownloads)
            .Select(_ => Task.Run(ProcessQueueAsync))
            .ToArray();
    }

    public ObservableCollection<DownloadEntryViewModel> Downloads { get; } = [];
    public ObservableCollection<DownloadHistoryEntry> DownloadHistory { get; } = [];
    public ObservableCollection<TorrentSnapshot> Torrents { get; } = [];
    public ObservableCollection<TorrentFileSelectionViewModel> TorrentFiles { get; } = [];
    public MediaDownloadViewModel MediaDownload => _mediaDownload;

    public LocalSharingViewModel LocalSharing => _localSharing;
    public IReadOnlyList<DownloadPriority> DownloadPriorities { get; } = Enum.GetValues<DownloadPriority>();

    public CatalogViewModel Catalog { get; }

    public UserSettings Settings { get; }

    [ObservableProperty]
    private bool enableDht;

    [ObservableProperty]
    private bool enablePeerExchange;

    [ObservableProperty]
    private DownloadEntryViewModel? selectedDownload;

    [ObservableProperty]
    private DownloadHistoryEntry? selectedHistoryEntry;

    [ObservableProperty]
    private string historySearchText = string.Empty;

    [ObservableProperty]
    private string downloadDirectory;

    [ObservableProperty]
    private string maxConcurrentDownloadsText;

    [ObservableProperty]
    private string maxConnectionsText;

    [ObservableProperty]
    private string globalMaxDownloadMegabytesPerSecondText;

    [ObservableProperty]
    private string scheduledStart = string.Empty;

    [ObservableProperty]
    private string scheduledStop = string.Empty;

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

    [RelayCommand]
    public async Task LoadHistoryAsync()
    {
        try
        {
            var entries = await _historyStore.SearchAsync(HistorySearchText, _shutdown.Token);
            await _dispatcher.InvokeAsync(() =>
            {
                DownloadHistory.Clear();
                foreach (var entry in entries)
                {
                    DownloadHistory.Add(entry);
                }

                SelectedHistoryEntry = null;
            });
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           InvalidOperationException or DbException)
        {
            Status = $"Impossible de charger l’historique : {exception.Message}";
            _logger.LogError(exception, "Could not load download history");
        }
    }

    [RelayCommand]
    private void ScheduleDownload()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var source) ||
            (source.Scheme != Uri.UriSchemeHttp && source.Scheme != Uri.UriSchemeHttps))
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

    [RelayCommand]
    private void RepeatSelectedHistoryDownload()
    {
        if (SelectedHistoryEntry is { } entry)
        {
            AddDownloadFromUrl(entry.Source);
        }
    }

    [RelayCommand]
    private void OpenSelectedHistoryLocation()
    {
        if (SelectedHistoryEntry is not { } entry)
        {
            return;
        }

        var directory = Path.GetDirectoryName(entry.FilePath);
        if (directory is null || !Directory.Exists(directory))
        {
            Status = "Le dossier du téléchargement n’existe plus.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", directory) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            Status = $"Impossible d’ouvrir le dossier : {exception.Message}";
            _logger.LogError(exception, "Could not open download history location {Path}", directory);
        }
    }

    [RelayCommand]
    private void BrowseDownloadDirectory()
    {
        var fallbackDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        var dialog = new OpenFolderDialog
        {
            Title = "Choisir le dossier de téléchargement",
            InitialDirectory = Directory.Exists(DownloadDirectory)
                ? DownloadDirectory
                : fallbackDirectory
        };

        if (dialog.ShowDialog() == true)
        {
            DownloadDirectory = dialog.FolderName;
        }
    }

    [RelayCommand]
    private void SaveSettings()
    {
        if (!int.TryParse(MaxConcurrentDownloadsText, NumberStyles.None, CultureInfo.InvariantCulture, out var maxConcurrentDownloads) ||
            !int.TryParse(MaxConnectionsText, NumberStyles.None, CultureInfo.InvariantCulture, out var maxConnections) ||
            !int.TryParse(GlobalMaxDownloadMegabytesPerSecondText, NumberStyles.None, CultureInfo.InvariantCulture, out var maxDownloadMegabytesPerSecond))
        {
            Status = "Les limites de téléchargement doivent être des nombres entiers valides.";
            return;
        }

        var updatedSettings = Settings with
        {
            DownloadDirectory = DownloadDirectory.Trim(),
            TorrentDestinationDirectory = TorrentDestinationDirectory.Trim(),
            MaxConcurrentDownloads = maxConcurrentDownloads,
            MaxConnections = maxConnections,
            GlobalMaxDownloadMegabytesPerSecond = maxDownloadMegabytesPerSecond,
            EnableDht = EnableDht,
            EnablePeerExchange = EnablePeerExchange,
            OllamaBaseUrl = OllamaBaseUrl.Trim(),
            OllamaModel = OllamaModel.Trim()
        };

        try
        {
            updatedSettings.Save();
            Settings.DownloadDirectory = updatedSettings.DownloadDirectory;
            Settings.TorrentDestinationDirectory = updatedSettings.TorrentDestinationDirectory;
            Settings.MaxConcurrentDownloads = updatedSettings.MaxConcurrentDownloads;
            Settings.MaxConnections = updatedSettings.MaxConnections;
            Settings.GlobalMaxDownloadMegabytesPerSecond = updatedSettings.GlobalMaxDownloadMegabytesPerSecond;
            Settings.EnableDht = updatedSettings.EnableDht;
            Settings.EnablePeerExchange = updatedSettings.EnablePeerExchange;
            Settings.OllamaBaseUrl = updatedSettings.OllamaBaseUrl;
            Settings.OllamaModel = updatedSettings.OllamaModel;
            _httpDownloadOptions.GlobalMaxDownloadBytesPerSecond =
                checked((long)Settings.GlobalMaxDownloadMegabytesPerSecond * 1024 * 1024);
            _torrentService.ConfigureNetworkOptions(Settings.CreateTorrentNetworkOptions());
            MediaDownload.DestinationDirectory = Settings.DownloadDirectory;
            DownloadDirectory = Settings.DownloadDirectory;
            TorrentDestinationDirectory = Settings.TorrentDestinationDirectory;
            Status = "Paramètres enregistrés. Les dossiers, la limite de débit et DHT/PEX sont actifs immédiatement; les limites de connexions et Ollama seront appliquées après redémarrage.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                           ArgumentException or InvalidDataException or NotSupportedException)
        {
            Status = $"Impossible d'enregistrer les paramètres : {exception.Message}";
            _logger.LogError(exception, "Could not save application settings");
        }
        catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
        {
            Status = $"Paramètres enregistrés, mais leur application a échoué : {exception.Message}";
            _logger.LogError(exception, "Could not apply saved application settings");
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
                if (!_queue.TryEnqueue(entry))
                {
                    entry.Status = "Échec";
                    entry.Error = "Impossible d'ajouter la reprise à la file.";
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
    private int selectedTabIndex;

    [ObservableProperty]
    private string status = "Prêt.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskLocalAiCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenMediaFromAiPromptCommand))]
    private string aiPrompt = string.Empty;

    [ObservableProperty]
    private string aiResponse = string.Empty;

    [ObservableProperty]
    private string ollamaBaseUrl;

    [ObservableProperty]
    private string ollamaModel;

    [ObservableProperty]
    private bool isLocalAiBusy;

    [RelayCommand(CanExecute = nameof(CanOpenMediaFromAiPrompt))]
    private async Task OpenMediaFromAiPromptAsync(CancellationToken cancellationToken)
    {
        var mediaUrl = ExtractFirstUrl(AiPrompt);
        if (mediaUrl is null)
        {
            Status = "Ajoutez un lien de vidéo ou de playlist YouTube dans le message.";
            return;
        }

        var route = await LinkRouter.RouteAsync(mediaUrl, cancellationToken).ConfigureAwait(true);
        if (route.Kind != RoutedKind.Media)
        {
            Status = "Le lien du message n’est pas une vidéo ou une playlist prise en charge.";
            return;
        }

        await OpenMediaUrlAsync(mediaUrl, cancellationToken);
    }

    private async Task OpenMediaUrlAsync(string mediaUrl, CancellationToken cancellationToken)
    {
        MediaDownload.MediaUrl = mediaUrl;
        SelectedTabIndex = 1;
        await MediaDownload.LoadVideoCommand.ExecuteAsync(cancellationToken);
        Status = MediaDownload.MediaStatus;
    }

    private bool CanOpenMediaFromAiPrompt() => !string.IsNullOrWhiteSpace(AiPrompt);

    private static string? ExtractFirstUrl(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token.Trim('"', '\'', '<', '>', '(', ')', '[', ']', '{', '}', ',', '.', ';', '!', '?'))
            .FirstOrDefault(token =>
                Uri.TryCreate(token, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps));

    [RelayCommand]
    private async Task AskLocalAiAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(AiPrompt))
        {
            Status = "Saisissez une question pour l’IA locale.";
            return;
        }

        var mediaUrl = ExtractFirstUrl(AiPrompt);
        if (mediaUrl is not null)
        {
            var route = await LinkRouter.RouteAsync(mediaUrl, cancellationToken).ConfigureAwait(true);
            if (route.Kind == RoutedKind.Media)
            {
                await OpenMediaUrlAsync(mediaUrl, cancellationToken);
                AiResponse = "Lien vidéo transmis au téléchargeur. Choisissez les pistes et confirmez le téléchargement dans l’onglet Médias.";
                return;
            }
        }

        IsLocalAiBusy = true;
        AiResponse = string.Empty;
        try
        {
            AiResponse = await _localAi.CompleteAsync(
                AiPrompt,
                "Tu es l’assistant local de HyperFetch. Réponds en français, avec des instructions concises et sûres.",
                cancellationToken).ConfigureAwait(false);
            Status = "Réponse reçue depuis Ollama.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Requête Ollama annulée.";
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException)
        {
            AiResponse = $"Impossible de joindre Ollama : {exception.Message}";
            Status = "L’IA locale n’est pas disponible.";
            _logger.LogWarning(exception, "Local Ollama request failed");
        }
        finally
        {
            IsLocalAiBusy = false;
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenMagnetCommand))]
    private string magnetUri = string.Empty;

    [ObservableProperty]
    private string torrentDestinationDirectory = string.Empty;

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
                EnqueueHttpDownload(link.Uri);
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var catalogCancellationToken = timeout.Token;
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
                catalogCancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is not { } finalUri ||
                (finalUri.Scheme != Uri.UriSchemeHttp && finalUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(finalUri.UserInfo))
            {
                throw new InvalidDataException("Le lien torrent redirige vers une adresse non autorisée.");
            }

            var maximumSize = TorrentPathValidator.MaximumTorrentFileSizeBytes;
            if (response.Content.Headers.ContentLength is { } contentLength &&
                (contentLength <= 0 || contentLength > maximumSize))
            {
                throw new InvalidDataException("La taille du fichier torrent dépasse la limite autorisée.");
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(catalogCancellationToken);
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
                var bytesRead = await responseStream.ReadAsync(buffer, catalogCancellationToken);
                if (bytesRead == 0)
                {
                    break;
                }

                totalBytes += bytesRead;
                if (totalBytes > maximumSize)
                {
                    throw new InvalidDataException("La taille du fichier torrent dépasse la limite autorisée.");
                }

                await output.WriteAsync(buffer.AsMemory(0, bytesRead), catalogCancellationToken);
            }

            if (totalBytes == 0)
            {
                throw new InvalidDataException("Le serveur a renvoyé un fichier torrent vide.");
            }

            await output.FlushAsync(catalogCancellationToken);
            var torrent = await _torrentService.OpenTorrentAsync(
                torrentPath,
                TorrentDestinationDirectory,
                catalogCancellationToken);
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

    private void EnqueueHttpDownload(Uri source)
    {
        var request = new DownloadRequest(source, Settings.DownloadDirectory);
        request.Validate();
        var entry = new DownloadEntryViewModel(request);
        Downloads.Insert(0, entry);
        if (!_queue.TryEnqueue(entry))
        {
            entry.Status = "Échec";
            entry.Error = "Impossible d'ajouter le téléchargement à la file.";
            _logger.LogError("Could not enqueue download {Source}", source);
            Status = "Impossible d'ajouter le téléchargement à la file.";
            return;
        }

        Status = "Téléchargement ajouté à la file.";
        Url = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanAddDownload))]
    private Task AddDownloadAsync() => AddDownloadFromUrlAsync(Url);



    public async Task AddDownloadFromUrlAsync(string rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return;
        }

        Status = "Analyse du lien...";
        try
        {
            var route = await LinkRouter.RouteAsync(rawUrl).ConfigureAwait(true);
            switch (route.Kind)
            {
                case RoutedKind.Media:
                    MediaDownload.MediaUrl = rawUrl.Trim();
                    SelectedTabIndex = 1;
                    Url = string.Empty;
                    await MediaDownload.LoadVideoCommand.ExecuteAsync(null);
                    Status = MediaDownload.MediaStatus;
                    return;
                case RoutedKind.TorrentMagnet:
                    MagnetUri = rawUrl.Trim();
                    await OpenMagnetCommand.ExecuteAsync(null);
                    Status = "Magnet détecté";
                    return;
                case RoutedKind.Reject:
                    Status = route.Reason ?? "Lien rejeté";
                    return;
            }

            var uri = new Uri(rawUrl.Trim());
            EnqueueHttpDownload(uri);
        }
        catch (Exception ex)
        {
            Status = $"Erreur : {ex.Message}";
        }
    }
    public void AddDownloadFromUrl(string rawUrl) => _ = AddDownloadFromUrlAsync(rawUrl);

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
        _queue.TryEnqueue(download);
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
            _queue.TryEnqueue(download);
        }

        Status = "Reprise des téléchargements en pause.";
    }

    public async Task StopAsync()
    {
        _torrentRefreshTimer.Stop();
        await _localSharing.StopAsync();
        _downloadScheduler.Dispose();
        _shutdown.Cancel();
        foreach (var active in _activeDownloads.Values)
        {
            active.Cancellation.Cancel();
        }

        await Task.WhenAll(_workers).ConfigureAwait(false);
        _queue.Dispose();
    }

    private async Task ProcessQueueAsync()
    {
        try
        {
            while (true)
            {
                var download = await _queue.DequeueAsync(_shutdown.Token).ConfigureAwait(false);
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

            var historyEntry = new DownloadHistoryEntry(
                0,
                download.Request.Source.AbsoluteUri,
                result.FilePath,
                result.BytesDownloaded,
                DateTimeOffset.UtcNow);
            try
            {
                await _historyStore.AddAsync(historyEntry, CancellationToken.None).ConfigureAwait(false);
                await _dispatcher.InvokeAsync(() => DownloadHistory.Insert(0, historyEntry));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                               InvalidOperationException or DbException)
            {
                await _dispatcher.InvokeAsync(() =>
                    Status = $"Téléchargement terminé, mais l’historique n’a pas pu être enregistré : {exception.Message}");
                _logger.LogError(exception, "Could not persist completed download {Path}", result.FilePath);
            }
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

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Torrents;
using HyperFetch.Downloads;
using Microsoft.Win32;
using Microsoft.Extensions.Logging;
using System.Windows;
using System.Windows.Threading;

namespace HyperFetch.UI.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IDownloadService _downloadService;
    private readonly ITorrentService _torrentService;
    private readonly MediaDownloadViewModel _mediaDownload;
    private readonly ILogger<MainViewModel> _logger;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _torrentRefreshTimer;
    private readonly Channel<DownloadEntryViewModel> _queue = Channel.CreateUnbounded<DownloadEntryViewModel>();
    private readonly ConcurrentDictionary<DownloadEntryViewModel, CancellationTokenSource> _activeDownloads = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task[] _workers;

    public MainViewModel(
        IDownloadService downloadService,
        ITorrentService torrentService,
        MediaDownloadViewModel mediaDownload,
        HttpDownloadOptions options,
        ILogger<MainViewModel> logger)
    {
        _downloadService = downloadService;
        _torrentService = torrentService;
        _mediaDownload = mediaDownload;
        _logger = logger;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var torrentRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        torrentRefreshTimer.Tick += (_, _) => RefreshTorrents();
        torrentRefreshTimer.Start();
        _torrentRefreshTimer = torrentRefreshTimer;
        _workers = Enumerable.Range(0, options.MaxConcurrentDownloads)
            .Select(_ => Task.Run(ProcessQueueAsync))
            .ToArray();
    }

    public ObservableCollection<DownloadEntryViewModel> Downloads { get; } = [];
    public ObservableCollection<TorrentSnapshot> Torrents { get; } = [];
    public ObservableCollection<TorrentFileSelectionViewModel> TorrentFiles { get; } = [];
    public MediaDownloadViewModel MediaDownload => _mediaDownload;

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

        try
        {
            var torrent = await _torrentService.OpenTorrentAsync(
                dialog.FileName,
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
            _logger.LogWarning(exception, "Could not open torrent file {TorrentPath}", dialog.FileName);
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

    [RelayCommand(CanExecute = nameof(CanAddDownload))]
    private void AddDownload()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var source))
        {
            Status = "Saisissez une URL HTTP ou HTTPS valide.";
            return;
        }

        var destination = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "HyperFetch");

        try
        {
            var request = new DownloadRequest(source, destination);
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

    [RelayCommand]
    private void PauseDownloads()
    {
        foreach (var active in _activeDownloads.Values)
        {
            active.Cancel();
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
            active.Cancel();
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
        _activeDownloads[download] = cancellation;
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
                download.Status = "Terminé";
            });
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
        }
    }
}

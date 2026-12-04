using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core.Sharing;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace HyperFetch.UI.ViewModels;

public partial class LocalSharingViewModel : ObservableObject
{
    private readonly ILocalFileSharingService _sharingService;
    private readonly UserSettings _settings;
    private readonly ILogger<LocalSharingViewModel> _logger;
    private readonly DispatcherTimer _peerRefreshTimer;
    private readonly CancellationTokenSource _shutdown = new();
    private bool _refreshingPeers;

    public LocalSharingViewModel(
        ILocalFileSharingService sharingService,
        UserSettings settings,
        ILogger<LocalSharingViewModel> logger)
    {
        _sharingService = sharingService;
        _settings = settings;
        _logger = logger;
        _peerRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _peerRefreshTimer.Tick += (_, _) => RefreshPeers();
    }

    public ObservableCollection<LocalSharedFile> SharedFiles { get; } = [];

    public ObservableCollection<LocalSharePeer> Peers { get; } = [];

    public ObservableCollection<LocalSharedFile> PeerFiles { get; } = [];

    [ObservableProperty]
    private LocalSharedFile? selectedSharedFile;

    [ObservableProperty]
    private LocalSharePeer? selectedPeer;

    partial void OnSelectedPeerChanged(LocalSharePeer? value)
    {
        if (!_refreshingPeers)
        {
            PeerFiles.Clear();
            SelectedPeerFile = null;
        }
    }

    [ObservableProperty]
    private LocalSharedFile? selectedPeerFile;

    [ObservableProperty]
    private string status = "Initialisation du partage local…";

    [ObservableProperty]
    private bool isAvailable;

    [ObservableProperty]
    private bool isBusy;

    public async Task StartAsync()
    {
        try
        {
            await _sharingService.StartAsync(_shutdown.Token);
            IsAvailable = true;
            RefreshSharedFiles();
            RefreshPeers();
            _peerRefreshTimer.Start();
            Status = "Recherche des appareils X-Save sur le réseau local…";
        }
        catch (Exception exception) when (exception is IOException or SocketException or InvalidOperationException)
        {
            Status = $"Le partage local n’a pas pu démarrer : {exception.Message}";
            _logger.LogError(exception, "Could not start local file sharing");
        }
    }

    [RelayCommand]
    private void SelectFilesToShare()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choisir les fichiers à partager sur le réseau local",
            Filter = "Tous les fichiers (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            _sharingService.AddSharedFiles(dialog.FileNames);
            RefreshSharedFiles();
            Status = $"{SharedFiles.Count} fichier(s) partagé(s) depuis cet appareil.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = $"Impossible de partager les fichiers sélectionnés : {exception.Message}";
            _logger.LogError(exception, "Could not add local files to the share");
        }
    }

    [RelayCommand]
    private void RemoveSharedFile(LocalSharedFile? file)
    {
        if (file is null)
        {
            return;
        }

        _sharingService.RemoveSharedFile(file.Id);
        RefreshSharedFiles();
        Status = $"« {file.Name} » n’est plus partagé.";
    }

    [RelayCommand]
    private void RefreshPeers()
    {
        if (!IsAvailable)
        {
            return;
        }

        var selectedId = SelectedPeer?.Id;
        _refreshingPeers = true;
        try
        {
            Peers.Clear();
            foreach (var peer in _sharingService.GetPeers())
            {
                Peers.Add(peer);
            }

            SelectedPeer = Peers.FirstOrDefault(peer => peer.Id == selectedId);
        }
        finally
        {
            _refreshingPeers = false;
        }

        if (SelectedPeer is null)
        {
            PeerFiles.Clear();
            SelectedPeerFile = null;
        }

        if (Peers.Count == 0)
        {
            Status = "Aucun autre appareil X-Save détecté. Vérifiez que les appareils sont sur le même réseau local.";
        }
        else if (!IsBusy)
        {
            Status = $"{Peers.Count} appareil(s) X-Save détecté(s) sur le réseau local.";
        }
    }

    [RelayCommand]
    private async Task LoadPeerFilesAsync()
    {
        if (SelectedPeer is not { } peer)
        {
            Status = "Sélectionnez un appareil du réseau local.";
            return;
        }

        IsBusy = true;
        try
        {
            var files = await _sharingService.GetPeerFilesAsync(peer, _shutdown.Token);
            PeerFiles.Clear();
            foreach (var file in files)
            {
                PeerFiles.Add(file);
            }

            SelectedPeerFile = null;
            Status = files.Count == 0
                ? $"{peer.DeviceName} ne partage actuellement aucun fichier."
                : $"{files.Count} fichier(s) disponible(s) depuis {peer.DeviceName}.";
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or SocketException or JsonException)
        {
            Status = $"Impossible de lire les fichiers de {peer.DeviceName} : {exception.Message}";
            _logger.LogError(exception, "Could not list files shared by {Peer}", peer.DeviceName);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DownloadPeerFileAsync()
    {
        if (SelectedPeer is not { } peer || SelectedPeerFile is not { } file)
        {
            Status = "Sélectionnez un appareil et un fichier à recevoir.";
            return;
        }

        IsBusy = true;
        try
        {
            var path = await _sharingService.DownloadFileAsync(
                peer,
                file,
                _settings.DownloadDirectory,
                _shutdown.Token);
            Status = $"Fichier reçu : {Path.GetFileName(path)}";
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or SocketException or UnauthorizedAccessException or ArgumentException)
        {
            Status = $"Le transfert a échoué : {exception.Message}";
            _logger.LogError(exception, "Could not receive {FileName} from {Peer}", file.Name, peer.DeviceName);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task StopAsync()
    {
        _peerRefreshTimer.Stop();
        _shutdown.Cancel();
        await _sharingService.StopAsync();
    }

    private void RefreshSharedFiles()
    {
        SharedFiles.Clear();
        foreach (var file in _sharingService.GetSharedFiles())
        {
            SharedFiles.Add(file);
        }
    }
}

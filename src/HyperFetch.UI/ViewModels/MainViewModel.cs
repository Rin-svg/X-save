using System.IO;
using System.Net.Http;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyperFetch.Core.Downloads;

namespace HyperFetch.UI.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IDownloadService _downloadService;

    public MainViewModel(IDownloadService downloadService)
    {
        _downloadService = downloadService;
    }

    public ObservableCollection<DownloadEntryViewModel> Downloads { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddDownloadCommand))]
    private string url = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddDownloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelDownloadCommand))]
    private bool isDownloading;

    [ObservableProperty]
    private string status = "Prêt.";

    [ObservableProperty]
    private double progressPercent;

    private bool CanAddDownload() => !IsDownloading && !string.IsNullOrWhiteSpace(Url);

    [RelayCommand(CanExecute = nameof(CanAddDownload))]
    private async Task AddDownloadAsync(CancellationToken cancellationToken)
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

        IsDownloading = true;
        ProgressPercent = 0;
        Status = "Préparation du téléchargement…";

        var progress = new Progress<DownloadProgress>(report =>
        {
            if (report.TotalBytes is > 0)
            {
                ProgressPercent = Math.Clamp(
                    (double)report.BytesReceived / report.TotalBytes.Value * 100,
                    0,
                    100);
            }

            Status = report.TotalBytes is null
                ? $"Téléchargé : {FormatBytes(report.BytesReceived)}"
                : $"Téléchargé : {FormatBytes(report.BytesReceived)} / {FormatBytes(report.TotalBytes.Value)}";
        });

        try
        {
            var result = await _downloadService.DownloadAsync(
                new DownloadRequest(source, destination),
                progress,
                cancellationToken);

            Downloads.Insert(0, new DownloadEntryViewModel(result.FilePath, result.BytesDownloaded));
            ProgressPercent = 100;
            Status = $"Téléchargement terminé : {result.FilePath}";
            Url = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = "Téléchargement annulé.";
        }
        catch (HttpRequestException exception)
        {
            Status = $"Erreur réseau : {exception.Message}";
        }
        catch (IOException exception)
        {
            Status = $"Erreur de fichier : {exception.Message}";
        }
        catch (ArgumentException exception)
        {
            Status = $"URL ou destination invalide : {exception.Message}";
        }
        finally
        {
            IsDownloading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsDownloading))]
    private void CancelDownload() => AddDownloadCommand.Cancel();

    private static string FormatBytes(long bytes)
    {
        string[] units = ["o", "Ko", "Mo", "Go", "To"];
        var size = (double)bytes;
        var unit = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size:0.##} {units[unit]}";
    }
}

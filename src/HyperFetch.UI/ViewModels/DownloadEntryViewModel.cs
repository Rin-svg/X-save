using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using HyperFetch.Core.Downloads;

namespace HyperFetch.UI.ViewModels;

public partial class DownloadEntryViewModel(DownloadRequest request) : ObservableObject
{
    public DownloadRequest Request { get; } = request;

    public string FileName => Path.GetFileName(FilePath) is { Length: > 0 } fileName
        ? fileName
        : Request.FileName ?? Request.Source.AbsolutePath.Split('/').LastOrDefault() ?? Request.Source.Host;

    [ObservableProperty]
    private string filePath = string.Empty;

    [ObservableProperty]
    private string status = "En attente";

    [ObservableProperty]
    private string error = string.Empty;

    [ObservableProperty]
    private long bytesReceived;

    [ObservableProperty]
    private long? totalBytes;

    [ObservableProperty]
    private double progressPercent;

    [ObservableProperty]
    private string speed = "0 o/s";

    private readonly Queue<(long Timestamp, long Bytes)> _speedSamples = [];

    partial void OnBytesReceivedChanged(long value) => OnPropertyChanged(nameof(Size));

    partial void OnTotalBytesChanged(long? value) => OnPropertyChanged(nameof(Size));

    public string Size => TotalBytes is > 0
        ? $"{FormatBytes(BytesReceived)} / {FormatBytes(TotalBytes.Value)}"
        : FormatBytes(BytesReceived);

    public void ReportProgress(DownloadProgress progress)
    {
        BytesReceived = progress.BytesReceived;
        TotalBytes = progress.TotalBytes;
        ProgressPercent = progress.TotalBytes is > 0
            ? Math.Clamp((double)progress.BytesReceived / progress.TotalBytes.Value * 100, 0, 100)
            : 0;

        var timestamp = Stopwatch.GetTimestamp();
        _speedSamples.Enqueue((timestamp, progress.BytesReceived));
        while (_speedSamples.Count > 1 &&
               Stopwatch.GetElapsedTime(_speedSamples.Peek().Timestamp, timestamp) > TimeSpan.FromSeconds(5))
        {
            _speedSamples.Dequeue();
        }

        if (_speedSamples.TryPeek(out var first))
        {
            var elapsedSeconds = Stopwatch.GetElapsedTime(first.Timestamp, timestamp).TotalSeconds;
            if (elapsedSeconds > 0)
            {
                Speed = $"{FormatBytes((long)((progress.BytesReceived - first.Bytes) / elapsedSeconds))}/s";
            }
        }
    }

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

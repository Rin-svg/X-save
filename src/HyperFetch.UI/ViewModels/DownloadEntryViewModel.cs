using System.IO;

namespace HyperFetch.UI.ViewModels;

public sealed class DownloadEntryViewModel(string filePath, long bytesDownloaded)
{
    public string FilePath { get; } = filePath;

    public string FileName => Path.GetFileName(FilePath);

    public string Size => FormatBytes(bytesDownloaded);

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

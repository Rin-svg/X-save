using CommunityToolkit.Mvvm.ComponentModel;
using HyperFetch.Core.Media;

namespace HyperFetch.UI.ViewModels;

public partial class MediaStreamChoiceViewModel : ObservableObject
{
    public MediaStreamChoiceViewModel(
        MediaStreamOption stream,
        string format,
        int? bitrateKbps,
        long estimatedSizeBytes,
        string quality)
    {
        Stream = stream;
        Format = format;
        BitrateKbps = bitrateKbps;
        EstimatedSize = FormatSize(estimatedSizeBytes);
        Quality = quality;
    }

    public MediaStreamOption Stream { get; }
    public string Format { get; }
    public int? BitrateKbps { get; }
    public string EstimatedSize { get; }
    public string Quality { get; }
    public string Description => $"{Format}  ·  {EstimatedSize}";

    [ObservableProperty]
    private bool isSelected;

    private static string FormatSize(long bytes) =>
        bytes <= 0 ? "Taille inconnue" : $"{bytes / 1_000_000d:0.0} Mo";
}

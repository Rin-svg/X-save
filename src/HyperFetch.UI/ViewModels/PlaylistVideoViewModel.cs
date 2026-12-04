using CommunityToolkit.Mvvm.ComponentModel;
using HyperFetch.Core.Media;

namespace HyperFetch.UI.ViewModels;

public partial class PlaylistVideoViewModel(MediaItem video) : ObservableObject
{
    public MediaItem Video { get; } = video;

    public string Title => Video.Title;

    public string Duration => Video.Duration?.ToString(@"hh\:mm\:ss") ?? "Durée inconnue";

    [ObservableProperty]
    private bool isSelected = true;

    [ObservableProperty]
    private string status = "Prêt";

    [ObservableProperty]
    private string filePath = string.Empty;

    [ObservableProperty]
    private string error = string.Empty;
}

using CommunityToolkit.Mvvm.ComponentModel;
using HyperFetch.Core.Media;

namespace HyperFetch.UI.ViewModels;

public partial class PlaylistVideoViewModel(MediaItem video, int playlistIndex) : ObservableObject
{
    public MediaItem Video { get; } = video;

    public int PlaylistIndex { get; } = playlistIndex;

    public string IndexText => PlaylistIndex.ToString("000");

    public string DurationText => Video.Duration is { } duration
        ? duration.ToString(@"hh\:mm\:ss")
        : "Durée inconnue";

    [ObservableProperty]
    private bool isSelected = true;

    [ObservableProperty]
    private string status = "Prêt";

    [ObservableProperty]
    private string? filePath;

    [ObservableProperty]
    private string? error;

    public string? Details => Error ?? FilePath;

    partial void OnErrorChanged(string? value) => OnPropertyChanged(nameof(Details));

    partial void OnFilePathChanged(string? value) => OnPropertyChanged(nameof(Details));
}

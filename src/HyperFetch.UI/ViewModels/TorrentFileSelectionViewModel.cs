using CommunityToolkit.Mvvm.ComponentModel;
using HyperFetch.Core.Torrents;

namespace HyperFetch.UI.ViewModels;

public partial class TorrentFileSelectionViewModel : ObservableObject
{
    public TorrentFileSelectionViewModel(TorrentFileSnapshot file)
    {
        Path = file.Path;
        Length = file.Length;
        Progress = file.Progress;
        IsSelected = file.IsSelected;
    }

    public string Path { get; }
    public long Length { get; }
    public double Progress { get; }

    [ObservableProperty]
    private bool isSelected;
}

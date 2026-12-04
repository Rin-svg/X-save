using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public interface IPlaylistAudioDownloader
{
    Task DownloadAudioAsync(
        MediaItem video,
        string destinationPath,
        CancellationToken cancellationToken);
}

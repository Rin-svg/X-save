using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public interface IYoutubeVideoStreamProvider
{
    Task<YoutubeStreamUris> GetStreamUrisAsync(
        string videoId,
        MediaStreamOption videoStream,
        MediaStreamOption audioStream,
        CancellationToken cancellationToken);
}

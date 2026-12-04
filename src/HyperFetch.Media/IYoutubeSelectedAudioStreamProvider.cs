using HyperFetch.Core.Media;

namespace HyperFetch.Media;

public interface IYoutubeSelectedAudioStreamProvider : IYoutubeAudioStreamProvider
{
    Task<Uri> GetAudioStreamUriAsync(
        string videoId,
        MediaStreamOption audioStream,
        CancellationToken cancellationToken);
}

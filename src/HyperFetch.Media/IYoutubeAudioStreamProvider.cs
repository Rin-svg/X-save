namespace HyperFetch.Media;

public interface IYoutubeAudioStreamProvider
{
    Task<Uri> GetAudioStreamUriAsync(string videoId, CancellationToken cancellationToken);
}

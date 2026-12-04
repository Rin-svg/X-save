using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class YoutubeExplodePlaylistAudioDownloaderTests
{
    [Fact]
    public async Task DownloadAudioAsync_UsesJ1DownloadServiceForValidatedGoogleVideoStream()
    {
        using var directory = new TemporaryDirectory();
        var streamUri = new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140&sig=private");
        var downloadService = new FakeDownloadService();
        var downloader = new YoutubeExplodePlaylistAudioDownloader(
            downloadService,
            new FakeAudioStreamProvider(streamUri));
        var destinationPath = Path.Combine(directory.Path, "temporary audio.part");
        var progressUpdates = new List<DownloadProgress>();

        await downloader.DownloadAudioAsync(
            new MediaItem("abcdefghijk", "Title", "Artist", null, null),
            destinationPath,
            CancellationToken.None,
            new InlineProgress<DownloadProgress>(progressUpdates.Add));

        Assert.NotNull(downloadService.Request);
        Assert.Equal(streamUri, downloadService.Request.Source);
        Assert.Equal(directory.Path, downloadService.Request.DestinationDirectory);
        Assert.Equal("temporary audio.part", downloadService.Request.FileName);
        Assert.Equal("audio", await File.ReadAllTextAsync(destinationPath));
        Assert.Contains(progressUpdates, update => update.BytesReceived == 5 && update.TotalBytes == 10);
    }

    [Theory]
    [InlineData("http://rr1---sn.googlevideo.com/videoplayback")]
    [InlineData("https://attacker.example/videoplayback")]
    public async Task DownloadAudioAsync_RejectsUnsafeStreamUri(string uri)
    {
        using var directory = new TemporaryDirectory();
        var downloadService = new FakeDownloadService();
        var downloader = new YoutubeExplodePlaylistAudioDownloader(
            downloadService,
            new FakeAudioStreamProvider(new Uri(uri)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => downloader.DownloadAudioAsync(
            new MediaItem("abcdefghijk", "Title", "Artist", null, null),
            Path.Combine(directory.Path, "audio.part"),
            CancellationToken.None));

        Assert.Null(downloadService.Request);
    }

    [Fact]
    public async Task DownloadAudioAsync_RejectsInvalidVideoIdBeforeRequestingStream()
    {
        using var directory = new TemporaryDirectory();
        var downloadService = new FakeDownloadService();
        var streamProvider = new FakeAudioStreamProvider(
            new Uri("https://rr1---sn.googlevideo.com/videoplayback"));
        var downloader = new YoutubeExplodePlaylistAudioDownloader(downloadService, streamProvider);

        await Assert.ThrowsAsync<ArgumentException>(() => downloader.DownloadAudioAsync(
            new MediaItem("invalid", "Title", "Artist", null, null),
            Path.Combine(directory.Path, "audio.part"),
            CancellationToken.None));

        Assert.Null(streamProvider.RequestedVideoId);
        Assert.Null(downloadService.Request);
    }

    private sealed class FakeAudioStreamProvider(Uri streamUri) : IYoutubeAudioStreamProvider
    {
        public string? RequestedVideoId { get; private set; }

        public Task<Uri> GetAudioStreamUriAsync(string videoId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedVideoId = videoId;
            return Task.FromResult(streamUri);
        }
    }

    private sealed class FakeDownloadService : IDownloadService
    {
        public DownloadRequest? Request { get; private set; }

        public async Task<DownloadResult> DownloadAsync(
            DownloadRequest request,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            var filePath = Path.Combine(request.DestinationDirectory, request.FileName!);
            await File.WriteAllTextAsync(filePath, "audio", cancellationToken);
            progress?.Report(new DownloadProgress(5, 10, 1, false));
            return new DownloadResult(filePath, 5);
        }

        public Task<IReadOnlyList<DownloadRequest>> GetResumableDownloadsAsync(
            string destinationDirectory,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<DownloadRequest>>([]);
        }

        public Task DiscardPartialDownloadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"HyperFetch.Media.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

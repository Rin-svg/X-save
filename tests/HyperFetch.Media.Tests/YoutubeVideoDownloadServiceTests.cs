using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class YoutubeVideoDownloadServiceTests
{
    [Fact]
    public async Task DownloadAsync_DownloadsBothStreamsAndMergesToSelectedContainer()
    {
        using var directory = new TemporaryDirectory();
        var videoUri = new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=137");
        var audioUri = new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140");
        var downloadService = new FakeDownloadService();
        var streamProvider = new FakeVideoStreamProvider(new YoutubeStreamUris(videoUri, audioUri));
        var runner = new FakeFfmpegProcessRunner();
        var service = new YoutubeVideoDownloadService(
            downloadService,
            streamProvider,
            new FfmpegVideoMerger("ffmpeg.exe", runner));

        var result = await service.DownloadAsync(
            CreateVideo(),
            CreateVideoStream(),
            CreateAudioStream(),
            directory.Path,
            "mp4");

        Assert.Equal(Path.Combine(directory.Path, "Safe_Title.mp4"), result);
        Assert.True(File.Exists(result));
        Assert.Equal(2, downloadService.Requests.Count);
        Assert.Contains(videoUri, downloadService.Requests.Select(request => request.Source));
        Assert.Contains(audioUri, downloadService.Requests.Select(request => request.Source));
        Assert.Equal("abcdefghijk", streamProvider.VideoId);
        Assert.Equal("137", streamProvider.VideoStreamId);
        Assert.Equal("140", streamProvider.AudioStreamId);
        Assert.Equal("ffmpeg.exe", runner.ExecutablePath);
        var arguments = Assert.IsAssignableFrom<IReadOnlyList<string>>(runner.Arguments);
        Assert.Contains("-map", arguments);
        Assert.Contains("0:v:0", arguments);
        Assert.Contains("1:a:0", arguments);
        Assert.Contains("copy", arguments);
        Assert.Contains("mp4", arguments);
        Assert.All(
            downloadService.Requests.Select(request => request.DestinationDirectory).Distinct(),
            temporaryDirectory => Assert.False(Directory.Exists(temporaryDirectory)));
    }

    [Fact]
    public async Task DownloadAsync_RejectsInvalidStreamSelectionsBeforeNetworkOrProcess()
    {
        using var directory = new TemporaryDirectory();
        var downloadService = new FakeDownloadService();
        var streamProvider = new FakeVideoStreamProvider(new YoutubeStreamUris(
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=137"),
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140")));
        var runner = new FakeFfmpegProcessRunner();
        var service = new YoutubeVideoDownloadService(
            downloadService,
            streamProvider,
            new FfmpegVideoMerger("ffmpeg.exe", runner));

        await Assert.ThrowsAsync<ArgumentException>(() => service.DownloadAsync(
            CreateVideo(),
            CreateAudioStream(),
            CreateAudioStream(),
            directory.Path,
            "mp4"));

        Assert.Empty(downloadService.Requests);
        Assert.Null(streamProvider.VideoId);
        Assert.Null(runner.Arguments);
    }

    [Fact]
    public async Task DownloadAsync_RejectsUnsafeStreamUriBeforeDownloading()
    {
        using var directory = new TemporaryDirectory();
        var downloadService = new FakeDownloadService();
        var streamProvider = new FakeVideoStreamProvider(new YoutubeStreamUris(
            new Uri("https://attacker.example/videoplayback"),
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140")));
        var service = new YoutubeVideoDownloadService(
            downloadService,
            streamProvider,
            new FfmpegVideoMerger("ffmpeg.exe", new FakeFfmpegProcessRunner()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DownloadAsync(
            CreateVideo(),
            CreateVideoStream(),
            CreateAudioStream(),
            directory.Path,
            "mp4"));

        Assert.Empty(downloadService.Requests);
    }

    [Fact]
    public async Task DownloadAsync_WhenSecondStreamFails_RemovesTemporaryFiles()
    {
        using var directory = new TemporaryDirectory();
        var downloadService = new FakeDownloadService { FailOnRequest = 2 };
        var streamProvider = new FakeVideoStreamProvider(new YoutubeStreamUris(
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=137"),
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140")));
        var service = new YoutubeVideoDownloadService(
            downloadService,
            streamProvider,
            new FfmpegVideoMerger("ffmpeg.exe", new FakeFfmpegProcessRunner()));

        await Assert.ThrowsAsync<HttpRequestException>(() => service.DownloadAsync(
            CreateVideo(),
            CreateVideoStream(),
            CreateAudioStream(),
            directory.Path,
            "mkv"));

        Assert.DoesNotContain(downloadService.CreatedFiles, File.Exists);
    }

    [Fact]
    public async Task DownloadAsync_RejectsUnsupportedContainerWithoutRequestingStreams()
    {
        using var directory = new TemporaryDirectory();
        var streamProvider = new FakeVideoStreamProvider(new YoutubeStreamUris(
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=137"),
            new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140")));
        var service = new YoutubeVideoDownloadService(
            new FakeDownloadService(),
            streamProvider,
            new FfmpegVideoMerger("ffmpeg.exe", new FakeFfmpegProcessRunner()));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.DownloadAsync(
            CreateVideo(),
            CreateVideoStream(),
            CreateAudioStream(),
            directory.Path,
            "avi"));

        Assert.Null(streamProvider.VideoId);
    }

    private static MediaItem CreateVideo() =>
        new("abcdefghijk", "Safe:Title", "Artist", TimeSpan.FromMinutes(3), null);

    private static MediaStreamOption CreateVideoStream() =>
        new("137", MediaStreamKind.VideoOnly, "mp4", "avc1", 2_000_000, 10_000_000, "1080p", 1920, 1080);

    private static MediaStreamOption CreateAudioStream() =>
        new("140", MediaStreamKind.AudioOnly, "m4a", "aac", 128_000, 1_000_000, null, null, null);

    private sealed class FakeVideoStreamProvider(YoutubeStreamUris streamUris) : IYoutubeVideoStreamProvider
    {
        public string? VideoId { get; private set; }

        public string? VideoStreamId { get; private set; }

        public string? AudioStreamId { get; private set; }

        public Task<YoutubeStreamUris> GetStreamUrisAsync(
            string videoId,
            MediaStreamOption videoStream,
            MediaStreamOption audioStream,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VideoId = videoId;
            VideoStreamId = videoStream.Id;
            AudioStreamId = audioStream.Id;
            return Task.FromResult(streamUris);
        }
    }

    private sealed class FakeDownloadService : IDownloadService
    {
        public int? FailOnRequest { get; init; }

        public List<DownloadRequest> Requests { get; } = [];

        public List<string> CreatedFiles { get; } = [];

        public async Task<DownloadResult> DownloadAsync(
            DownloadRequest request,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Requests.Count == FailOnRequest)
            {
                throw new HttpRequestException("Simulated stream failure.");
            }

            var filePath = Path.Combine(request.DestinationDirectory, request.FileName!);
            CreatedFiles.Add(filePath);
            await File.WriteAllTextAsync(filePath, "stream", cancellationToken);
            return new DownloadResult(filePath, 6);
        }

        public Task<IReadOnlyList<DownloadRequest>> GetResumableDownloadsAsync(
            string destinationDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DownloadRequest>>([]);

        public Task DiscardPartialDownloadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFfmpegProcessRunner : IFfmpegProcessRunner
    {
        public string? ExecutablePath { get; private set; }

        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExecutablePath = executablePath;
            Arguments = arguments;
            File.WriteAllText(arguments[^1], "merged video");
            return Task.CompletedTask;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"HyperFetch.Video.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}

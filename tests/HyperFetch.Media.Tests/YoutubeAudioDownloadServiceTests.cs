using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class YoutubeAudioDownloadServiceTests
{
    [Fact]
    public async Task DownloadAsync_M4a_UsesSelectedStreamAndKeepsM4aWithoutFfmpeg()
    {
        using var directory = new TemporaryDirectory();
        var uri = new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140");
        var downloadService = new FakeDownloadService();
        var streamProvider = new FakeAudioStreamProvider(uri);
        var service = new YoutubeAudioDownloadService(
            downloadService,
            streamProvider,
            new FakeFfmpegProcessRunner(),
            () => throw new InvalidOperationException("FFmpeg should not be needed for M4A."));

        var result = await service.DownloadAsync(
            new MediaItem("abcdefghijk", "A Title", "An Artist", TimeSpan.FromMinutes(3), null),
            new MediaStreamOption("140", MediaStreamKind.AudioOnly, "m4a", "mp4a.40.2", 128_000, 1_000, null, null, null),
            directory.Path,
            "m4a",
            null);

        Assert.Equal(Path.Combine(directory.Path, "A Title.m4a"), result);
        Assert.True(File.Exists(result));
        Assert.Equal("abcdefghijk", streamProvider.VideoId);
        Assert.Equal("140", streamProvider.StreamId);
        Assert.Equal(uri, downloadService.Request?.Source);
    }

    [Fact]
    public async Task DownloadAsync_Mp3_ConvertsAtSelectedBitrate()
    {
        using var directory = new TemporaryDirectory();
        var downloadService = new FakeDownloadService();
        var runner = new FakeFfmpegProcessRunner();
        var service = new YoutubeAudioDownloadService(
            downloadService,
            new FakeAudioStreamProvider(new Uri("https://rr1---sn.googlevideo.com/videoplayback?itag=140")),
            runner,
            () => "ffmpeg.exe");

        var result = await service.DownloadAsync(
            new MediaItem("abcdefghijk", "A Title", "An Artist", TimeSpan.FromMinutes(3), null),
            new MediaStreamOption("140", MediaStreamKind.AudioOnly, "m4a", "mp4a.40.2", 128_000, 1_000, null, null, null),
            directory.Path,
            "mp3",
            256);

        Assert.Equal(Path.Combine(directory.Path, "A Title.mp3"), result);
        Assert.True(File.Exists(result));
        Assert.Contains("256k", runner.Arguments!);
    }

    private sealed class FakeAudioStreamProvider(Uri uri) : IYoutubeSelectedAudioStreamProvider
    {
        public string? VideoId { get; private set; }
        public string? StreamId { get; private set; }

        public Task<Uri> GetAudioStreamUriAsync(string videoId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VideoId = videoId;
            return Task.FromResult(uri);
        }

        public Task<Uri> GetAudioStreamUriAsync(
            string videoId,
            MediaStreamOption audioStream,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VideoId = videoId;
            StreamId = audioStream.Id;
            return Task.FromResult(uri);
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
            await File.WriteAllTextAsync(filePath, "audio stream", cancellationToken);
            return new DownloadResult(filePath, 12);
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
        public IReadOnlyList<string>? Arguments { get; private set; }

        public Task RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Arguments = arguments;
            File.WriteAllText(arguments[^1], "converted audio");
            return Task.CompletedTask;
        }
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

using System.Runtime.CompilerServices;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class PlaylistMp3ServiceTests
{
    [Fact]
    public async Task ConvertSelectedAsync_OrdersSelectedItemsAndContinuesAfterItemFailure()
    {
        var videos = new[]
        {
            CreateVideo("abcdefghijk", "First"),
            CreateVideo("lmnopqrstuv", "Second"),
            CreateVideo("wxyzABCDEFG", "Third")
        };
        var catalog = new FakeMediaCatalog(videos);
        var downloader = new FakePlaylistAudioDownloader("lmnopqrstuv");
        var runner = new FakeFfmpegProcessRunner();
        var converter = new FfmpegMp3Converter("ffmpeg.exe", runner);
        var service = new PlaylistMp3Service(catalog, downloader, converter);
        using var directory = new TemporaryDirectory();
        var progressUpdates = new List<PlaylistMp3Progress>();

        var conversions = await service.ConvertSelectedAsync(
            new MediaSource("PL1234567890", MediaSourceKind.Playlist),
            new HashSet<string>(["abcdefghijk", "lmnopqrstuv", "wxyzABCDEFG"], StringComparer.Ordinal),
            directory.Path,
            192,
            progress: new InlineProgress<PlaylistMp3Progress>(progressUpdates.Add));

        Assert.Equal(3, conversions.Count);
        Assert.True(conversions[0].Succeeded);
        Assert.False(conversions[1].Succeeded);
        Assert.IsType<IOException>(conversions[1].Error);
        Assert.True(conversions[2].Succeeded);
        Assert.Equal("001 - First.mp3", Path.GetFileName(conversions[0].FilePath));
        Assert.Equal("003 - Third.mp3", Path.GetFileName(conversions[2].FilePath));
        Assert.Equal(3, downloader.DownloadedVideoIds.Count);
        Assert.All(downloader.TemporaryAudioPaths, path => Assert.False(File.Exists(path)));
        Assert.Contains(progressUpdates, update =>
            update.Video.Id == "abcdefghijk" &&
            update.Status == "Téléchargement" &&
            update.BytesReceived == 50 &&
            update.TotalBytes == 100);
    }

    [Fact]
    public async Task ConvertSelectedAsync_PropagatesCancellationAndCleansTemporaryAudio()
    {
        using var cancellationSource = new CancellationTokenSource();
        var catalog = new FakeMediaCatalog([CreateVideo("abcdefghijk", "First")]);
        var downloader = new FakePlaylistAudioDownloader(cancellationSource);
        var service = new PlaylistMp3Service(
            catalog,
            downloader,
            new FfmpegMp3Converter("ffmpeg.exe", new FakeFfmpegProcessRunner()));
        using var directory = new TemporaryDirectory();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ConvertSelectedAsync(
            new MediaSource("PL1234567890", MediaSourceKind.Playlist),
            new HashSet<string>(["abcdefghijk"], StringComparer.Ordinal),
            directory.Path,
            192,
            cancellationSource.Token));

        Assert.All(downloader.TemporaryAudioPaths, path => Assert.False(File.Exists(path)));
    }

    [Fact]
    public async Task ConvertSelectedAsync_RejectsEmptySelection()
    {
        var service = new PlaylistMp3Service(
            new FakeMediaCatalog([]),
            new FakePlaylistAudioDownloader(),
            new FfmpegMp3Converter("ffmpeg.exe", new FakeFfmpegProcessRunner()));

        await Assert.ThrowsAsync<ArgumentException>(() => service.ConvertSelectedAsync(
            new MediaSource("PL1234567890", MediaSourceKind.Playlist),
            new HashSet<string>(StringComparer.Ordinal),
            Path.GetTempPath(),
            192));
    }

    [Fact]
    public async Task ConvertSelectedAsync_DoesNotResolveFfmpegUntilASelectedItemIsConverted()
    {
        var catalog = new FakeMediaCatalog([]);
        var downloader = new FakePlaylistAudioDownloader();
        var converterRequested = false;
        var service = new PlaylistMp3Service(
            catalog,
            downloader,
            () =>
            {
                converterRequested = true;
                throw new FileNotFoundException("FFmpeg is missing.");
            });

        await Assert.ThrowsAsync<ArgumentException>(() => service.ConvertSelectedAsync(
            new MediaSource("PL1234567890", MediaSourceKind.Playlist),
            new HashSet<string>(StringComparer.Ordinal),
            Path.GetTempPath(),
            192));

        Assert.False(converterRequested);
    }

    private static MediaItem CreateVideo(string id, string title) =>
        new(id, title, "Artist", TimeSpan.FromMinutes(3), null);

    private sealed class FakeMediaCatalog(IReadOnlyList<MediaItem> videos) : IMediaCatalog
    {
        public Task<MediaItem> GetVideoAsync(
            MediaSource source,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
            MediaSource source,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
            MediaSource source,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var video in videos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return video;
                await Task.Yield();
            }
        }
    }

    private sealed class FakePlaylistAudioDownloader : IPlaylistAudioDownloader
    {
        private readonly string? _failedVideoId;
        private readonly CancellationTokenSource? _cancellationSource;

        public FakePlaylistAudioDownloader(string? failedVideoId = null)
        {
            _failedVideoId = failedVideoId;
        }

        public FakePlaylistAudioDownloader(CancellationTokenSource cancellationSource)
        {
            _cancellationSource = cancellationSource;
        }

        public List<string> DownloadedVideoIds { get; } = [];

        public List<string> TemporaryAudioPaths { get; } = [];

        public async Task DownloadAudioAsync(
            MediaItem video,
            string destinationPath,
            CancellationToken cancellationToken,
            IProgress<DownloadProgress>? progress = null)
        {
            TemporaryAudioPaths.Add(destinationPath);
            DownloadedVideoIds.Add(video.Id);
            if (video.Id == _failedVideoId)
            {
                throw new IOException("Audio stream unavailable.");
            }

            await File.WriteAllTextAsync(destinationPath, "audio", cancellationToken);
            progress?.Report(new DownloadProgress(50, 100, 1, false));
            if (_cancellationSource is not null)
            {
                await _cancellationSource.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class FakeFfmpegProcessRunner : IFfmpegProcessRunner
    {
        public Task RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.WriteAllText(arguments[^1], "mp3");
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

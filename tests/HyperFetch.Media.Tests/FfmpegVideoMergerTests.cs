using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class FfmpegVideoMergerTests
{
    [Fact]
    public async Task MergeAsync_UsesArgumentListAndDoesNotOverwriteExistingVideos()
    {
        using var directory = new TemporaryDirectory();
        var videoPath = Path.Combine(directory.Path, "video stream");
        var audioPath = Path.Combine(directory.Path, "audio stream");
        await File.WriteAllTextAsync(videoPath, "video");
        await File.WriteAllTextAsync(audioPath, "audio");
        var runner = new FakeFfmpegProcessRunner();
        var merger = new FfmpegVideoMerger("ffmpeg.exe", runner);

        var firstPath = await merger.MergeAsync(
            videoPath,
            audioPath,
            directory.Path,
            @"..\CON: Film",
            "mp4");
        var secondPath = await merger.MergeAsync(
            videoPath,
            audioPath,
            directory.Path,
            @"..\CON: Film",
            "mp4");

        Assert.Equal(".._CON_ Film.mp4", Path.GetFileName(firstPath));
        Assert.Equal(".._CON_ Film (1).mp4", Path.GetFileName(secondPath));
        Assert.Equal("ffmpeg.exe", runner.ExecutablePath);
        var arguments = Assert.IsAssignableFrom<IReadOnlyList<string>>(runner.Arguments);
        Assert.Contains(videoPath, arguments);
        Assert.Contains(audioPath, arguments);
        Assert.Contains("0:v:0", arguments);
        Assert.Contains("1:a:0", arguments);
        Assert.Contains("+faststart", arguments);
        Assert.Equal("mp4", await File.ReadAllTextAsync(firstPath));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.part.mp4"));
    }

    [Fact]
    public async Task MergeAsync_UsesMatroskaForMkv()
    {
        using var directory = new TemporaryDirectory();
        var videoPath = Path.Combine(directory.Path, "video");
        var audioPath = Path.Combine(directory.Path, "audio");
        await File.WriteAllTextAsync(videoPath, "video");
        await File.WriteAllTextAsync(audioPath, "audio");
        var runner = new FakeFfmpegProcessRunner();
        var merger = new FfmpegVideoMerger("ffmpeg.exe", runner);

        var result = await merger.MergeAsync(videoPath, audioPath, directory.Path, "Movie", "mkv");

        var arguments = Assert.IsAssignableFrom<IReadOnlyList<string>>(runner.Arguments);
        Assert.Contains("matroska", arguments);
        Assert.Equal(".mkv", Path.GetExtension(result));
    }

    [Fact]
    public async Task MergeAsync_RejectsUnsupportedContainerBeforeRunningProcess()
    {
        using var directory = new TemporaryDirectory();
        var videoPath = Path.Combine(directory.Path, "video");
        var audioPath = Path.Combine(directory.Path, "audio");
        await File.WriteAllTextAsync(videoPath, "video");
        await File.WriteAllTextAsync(audioPath, "audio");
        var runner = new FakeFfmpegProcessRunner();
        var merger = new FfmpegVideoMerger("ffmpeg.exe", runner);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => merger.MergeAsync(
            videoPath,
            audioPath,
            directory.Path,
            "Movie",
            "avi"));

        Assert.Null(runner.Arguments);
    }

    [Fact]
    public async Task MergeAsync_RemovesPartialOutputWhenFfmpegFails()
    {
        using var directory = new TemporaryDirectory();
        var videoPath = Path.Combine(directory.Path, "video");
        var audioPath = Path.Combine(directory.Path, "audio");
        await File.WriteAllTextAsync(videoPath, "video");
        await File.WriteAllTextAsync(audioPath, "audio");
        var runner = new FakeFfmpegProcessRunner { Failure = new InvalidOperationException("FFmpeg failed.") };
        var merger = new FfmpegVideoMerger("ffmpeg.exe", runner);

        await Assert.ThrowsAsync<InvalidOperationException>(() => merger.MergeAsync(
            videoPath,
            audioPath,
            directory.Path,
            "Movie",
            "mp4"));

        Assert.Empty(Directory.GetFiles(directory.Path, "*.part.mp4"));
    }

    private sealed class FakeFfmpegProcessRunner : IFfmpegProcessRunner
    {
        public InvalidOperationException? Failure { get; init; }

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
            if (Failure is not null)
            {
                return Task.FromException(Failure);
            }

            File.WriteAllText(arguments[^1], "mp4");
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

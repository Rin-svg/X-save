using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class FfmpegMp3ConverterTests
{
    [Fact]
    public void FindExecutable_PrefersBundledToolsDirectory()
    {
        using var directory = new TemporaryDirectory();
        var bundledDirectory = Directory.CreateDirectory(
            Path.Combine(directory.Path, "tools", "ffmpeg"));
        var executable = Path.Combine(bundledDirectory.FullName, "ffmpeg.exe");
        File.WriteAllText(executable, string.Empty);

        var found = FfmpegLocator.FindExecutable(directory.Path, string.Empty);

        Assert.Equal(executable, found);
    }

    [Fact]
    public void FindExecutable_SearchesPathDirectories()
    {
        using var directory = new TemporaryDirectory();
        var executable = Path.Combine(directory.Path, "ffmpeg.exe");
        File.WriteAllText(executable, string.Empty);

        var found = FfmpegLocator.FindExecutable(
            Path.Combine(directory.Path, "application"),
            directory.Path);

        Assert.Equal(executable, found);
    }

    [Fact]
    public void FindExecutable_WhenMissing_ProvidesInstallationGuidance()
    {
        using var directory = new TemporaryDirectory();

        var exception = Assert.Throws<FileNotFoundException>(() =>
            FfmpegLocator.FindExecutable(directory.Path, string.Empty));

        Assert.Contains("ffmpeg.org/download.html", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConvertAsync_UsesSeparateArgumentsAndCreatesSafeNonOverwritingName()
    {
        using var directory = new TemporaryDirectory();
        var inputPath = Path.Combine(directory.Path, "source audio.m4a");
        var outputDirectory = Path.Combine(directory.Path, "output");
        await File.WriteAllTextAsync(inputPath, "audio");
        var runner = new FakeFfmpegProcessRunner();
        var converter = new FfmpegMp3Converter("ffmpeg.exe", runner);

        var firstPath = await converter.ConvertAsync(
            inputPath,
            outputDirectory,
            @"..\CON: Track",
            "Artist\nInjected",
            192);
        var firstArguments = Assert.IsAssignableFrom<IReadOnlyList<string>>(runner.Arguments);
        var secondPath = await converter.ConvertAsync(
            inputPath,
            outputDirectory,
            @"..\CON: Track",
            "Artist",
            192);

        Assert.Equal(outputDirectory, Path.GetDirectoryName(firstPath));
        Assert.Equal(@".._CON_ Track.mp3", Path.GetFileName(firstPath));
        Assert.Equal(@".._CON_ Track (1).mp3", Path.GetFileName(secondPath));
        Assert.Equal("ffmpeg.exe", runner.ExecutablePath);
        Assert.Contains(inputPath, firstArguments);
        Assert.Contains("192k", firstArguments);
        Assert.Contains("title=..\\CON: Track", firstArguments);
        Assert.Contains("artist=ArtistInjected", firstArguments);
        Assert.Equal("mp3", Path.GetExtension(firstPath).TrimStart('.'));
        Assert.Empty(Directory.GetFiles(outputDirectory, "*.part.mp3"));
    }

    [Fact]
    public async Task ConvertAsync_RejectsUnsupportedBitrateBeforeLaunchingProcess()
    {
        using var directory = new TemporaryDirectory();
        var inputPath = Path.Combine(directory.Path, "source.m4a");
        await File.WriteAllTextAsync(inputPath, "audio");
        var runner = new FakeFfmpegProcessRunner();
        var converter = new FfmpegMp3Converter("ffmpeg.exe", runner);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => converter.ConvertAsync(
            inputPath,
            directory.Path,
            "Title",
            "Artist",
            160));

        Assert.Null(runner.Arguments);
    }

    [Fact]
    public async Task ConvertAsync_RemovesPartialOutputWhenFfmpegFails()
    {
        using var directory = new TemporaryDirectory();
        var inputPath = Path.Combine(directory.Path, "source.m4a");
        var outputDirectory = Path.Combine(directory.Path, "output");
        await File.WriteAllTextAsync(inputPath, "audio");
        var runner = new FakeFfmpegProcessRunner { Failure = new InvalidOperationException("transcoding failed") };
        var converter = new FfmpegMp3Converter("ffmpeg.exe", runner);

        await Assert.ThrowsAsync<InvalidOperationException>(() => converter.ConvertAsync(
            inputPath,
            outputDirectory,
            "Title",
            "Artist",
            128));

        Assert.Empty(Directory.GetFiles(outputDirectory));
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

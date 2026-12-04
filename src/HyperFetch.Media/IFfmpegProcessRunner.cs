namespace HyperFetch.Media;

public interface IFfmpegProcessRunner
{
    Task RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken);
}

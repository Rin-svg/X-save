namespace HyperFetch.Media;

public static class FfmpegLocator
{
    public static string FindExecutable(string applicationDirectory, string? pathValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);

        var executableName = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var localPath = Path.Combine(applicationDirectory, "tools", "ffmpeg", executableName);
        if (File.Exists(localPath))
        {
            return Path.GetFullPath(localPath);
        }

        var path = pathValue ?? Environment.GetEnvironmentVariable("PATH");
        foreach (var directory in (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), executableName);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        throw new FileNotFoundException(
            "FFmpeg est introuvable. Placez ffmpeg dans tools/ffmpeg ou installez-le depuis https://ffmpeg.org/download.html.");
    }
}

using System.Diagnostics;
using System.Text.Json;

namespace HyperFetch.Media;

public sealed record YtDlpMediaInfo(
    string Title,
    string? Artist,
    TimeSpan? Duration,
    Uri? ThumbnailUrl,
    IReadOnlyList<YtDlpFormat> Formats);

public sealed record YtDlpFormat(
    string Id,
    string Container,
    string? Vcodec,
    string? Acodec,
    int? Height,
    long BitrateBitsPerSecond,
    long SizeBytes);

public sealed class YtDlpMediaDownloader
{
    private readonly string _executablePath;

    public YtDlpMediaDownloader(string applicationDirectory)
    {
        _executablePath = FindExecutable(applicationDirectory);
    }

    public async Task<YtDlpMediaInfo> GetInfoAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var output = await RunAsync(
            url,
            ["--dump-single-json", "--no-playlist", "--no-warnings", url],
            cancellationToken).ConfigureAwait(false);

        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;
        var title = root.TryGetProperty("title", out var titleElement)
            ? titleElement.GetString()
            : null;
        var artist = root.TryGetProperty("uploader", out var uploaderElement)
            ? uploaderElement.GetString()
            : null;
        var duration = root.TryGetProperty("duration", out var durationElement) &&
                       durationElement.TryGetDouble(out var durationValue)
            ? TimeSpan.FromSeconds(durationValue)
            : (TimeSpan?)null;
        Uri.TryCreate(
            root.TryGetProperty("thumbnail", out var thumbnailElement)
                ? thumbnailElement.GetString()
                : null,
            UriKind.Absolute,
            out var thumbnail);

        var formats = new List<YtDlpFormat>();
        if (root.TryGetProperty("formats", out var formatsElement))
        {
            foreach (var item in formatsElement.EnumerateArray())
            {
                var id = item.TryGetProperty("format_id", out var idElement)
                    ? idElement.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var container = item.TryGetProperty("ext", out var extElement)
                    ? extElement.GetString() ?? "media"
                    : "media";
                var vcodec = item.TryGetProperty("vcodec", out var vcodecElement)
                    ? vcodecElement.GetString()
                    : null;
                var acodec = item.TryGetProperty("acodec", out var acodecElement)
                    ? acodecElement.GetString()
                    : null;
                var height = item.TryGetProperty("height", out var heightElement) &&
                             heightElement.ValueKind == JsonValueKind.Number
                    ? heightElement.GetInt32()
                    : (int?)null;
                var bitrate = item.TryGetProperty("tbr", out var bitrateElement) &&
                              bitrateElement.TryGetDouble(out var bitrateValue)
                    ? (long)(bitrateValue * 1000)
                    : 0L;
                var size = item.TryGetProperty("filesize", out var filesizeElement) &&
                           filesizeElement.TryGetInt64(out var filesizeValue)
                    ? filesizeValue
                    : item.TryGetProperty("filesize_approx", out var approximateElement) &&
                      approximateElement.TryGetInt64(out var approximateValue)
                        ? approximateValue
                        : 0L;

                formats.Add(new YtDlpFormat(
                    id,
                    container,
                    vcodec,
                    acodec,
                    height,
                    bitrate,
                    size));
            }
        }

        return new YtDlpMediaInfo(
            title ?? "Média",
            artist,
            duration,
            thumbnail,
            formats);
    }

    public async Task<string> DownloadAsync(
        string url,
        string formatId,
        bool isAudio,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var arguments = new List<string>
        {
            "--no-playlist",
            "--no-warnings",
            "--newline",
            "--print", "after_move:filepath",
            "-P", destinationDirectory,
            "-o", "%(title).180B [%(id)s].%(ext)s",
            "-f", isAudio ? formatId : $"{formatId}+bestaudio/best"
        };

        if (isAudio)
        {
            arguments.AddRange(["--extract-audio", "--audio-format", "mp3"]);
        }
        else
        {
            arguments.AddRange(["--merge-output-format", "mp4"]);
        }

        arguments.Add(url);
        var output = await RunAsync(url, arguments, cancellationToken).ConfigureAwait(false);
        var path = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .LastOrDefault(line => File.Exists(line));
        if (path is not null)
        {
            return path;
        }

        var extension = isAudio ? ".mp3" : ".mp4";
        var created = Directory.EnumerateFiles(destinationDirectory, $"*{extension}", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
        return created is not null
            ? created
            : throw new InvalidOperationException("yt-dlp n’a produit aucun fichier téléchargé.");
    }

    private async Task<string> RunAsync(
        string url,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var ffmpegDirectory = Path.GetDirectoryName(FfmpegLocator.FindExecutable(AppContext.BaseDirectory));
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };
        startInfo.ArgumentList.Add("--ffmpeg-location");
        startInfo.ArgumentList.Add(ffmpegDirectory ?? string.Empty);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("yt-dlp n’a pas pu démarrer.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"yt-dlp a échoué ({process.ExitCode}) : {(string.IsNullOrWhiteSpace(stderr) ? "erreur inconnue" : stderr.Trim())}");
        }

        return stdout;
    }

    private static string FindExecutable(string applicationDirectory)
    {
        var local = Path.Combine(applicationDirectory, "tools", "yt-dlp", "yt-dlp.exe");
        if (File.Exists(local))
        {
            return Path.GetFullPath(local);
        }

        var name = OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), name);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        throw new FileNotFoundException(
            "yt-dlp est introuvable. Placez yt-dlp.exe dans tools/yt-dlp.");
    }
}

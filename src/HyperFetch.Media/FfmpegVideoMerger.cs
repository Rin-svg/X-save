namespace HyperFetch.Media;

public sealed class FfmpegVideoMerger
{
    private static readonly HashSet<string> SupportedContainers = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp4",
        "mkv"
    };

    private readonly string _executablePath;
    private readonly IFfmpegProcessRunner _processRunner;

    public FfmpegVideoMerger(string executablePath, IFfmpegProcessRunner processRunner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public async Task<string> MergeAsync(
        string videoPath,
        string audioPath,
        string destinationDirectory,
        string title,
        string container,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(audioPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(container);

        if (!SupportedContainers.Contains(container))
        {
            throw new ArgumentOutOfRangeException(nameof(container), "Conteneurs pris en charge : mp4 et mkv.");
        }

        var fullVideoPath = Path.GetFullPath(videoPath);
        var fullAudioPath = Path.GetFullPath(audioPath);
        if (!File.Exists(fullVideoPath))
        {
            throw new FileNotFoundException("Le flux vidéo téléchargé est introuvable.", fullVideoPath);
        }

        if (!File.Exists(fullAudioPath))
        {
            throw new FileNotFoundException("Le flux audio téléchargé est introuvable.", fullAudioPath);
        }

        var fullDestinationDirectory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullDestinationDirectory);
        var safeTitle = SanitizeFileName(title);
        var normalizedContainer = container.ToLowerInvariant();
        var temporaryPath = Path.Combine(
            fullDestinationDirectory,
            $".{Guid.NewGuid():N}.part.{normalizedContainer}");

        try
        {
            var arguments = new List<string>
            {
                "-hide_banner",
                "-loglevel", "error",
                "-nostdin",
                "-i", fullVideoPath,
                "-i", fullAudioPath,
                "-map", "0:v:0",
                "-map", "1:a:0",
                "-c", "copy"
            };

            if (normalizedContainer == "mp4")
            {
                arguments.Add("-movflags");
                arguments.Add("+faststart");
            }

            arguments.Add("-f");
            arguments.Add(normalizedContainer == "mkv" ? "matroska" : normalizedContainer);
            arguments.Add(temporaryPath);

            await _processRunner.RunAsync(_executablePath, arguments, cancellationToken)
                .ConfigureAwait(false);

            if (!File.Exists(temporaryPath) || new FileInfo(temporaryPath).Length == 0)
            {
                throw new InvalidDataException("FFmpeg n’a pas produit de vidéo fusionnée valide.");
            }

            return MoveToAvailablePath(temporaryPath, fullDestinationDirectory, safeTitle, normalizedContainer);
        }
        catch
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }
    }

    private static string MoveToAvailablePath(
        string temporaryPath,
        string directory,
        string title,
        string extension)
    {
        for (var suffix = 0; ; suffix++)
        {
            var fileName = suffix == 0
                ? $"{title}.{extension}"
                : $"{title} ({suffix}).{extension}";
            var candidatePath = Path.Combine(directory, fileName);
            if (File.Exists(candidatePath))
            {
                continue;
            }

            try
            {
                File.Move(temporaryPath, candidatePath);
                return candidatePath;
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
            }
        }
    }

    private static string SanitizeFileName(string title)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars()
            .Concat("<>:\"/\\|?*")
            .ToHashSet();
        var safeName = new string(title
            .Select(character => invalidCharacters.Contains(character) || char.IsControl(character) ? '_' : character)
            .ToArray())
            .Trim()
            .TrimEnd('.', ' ');

        if (safeName.Length > 120)
        {
            safeName = safeName[..120].TrimEnd('.', ' ');
        }

        if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..")
        {
            return "video";
        }

        var baseName = Path.GetFileNameWithoutExtension(safeName).TrimEnd('.', ' ').ToUpperInvariant();
        if (baseName is "CON" or "PRN" or "AUX" or "NUL" ||
            (baseName.Length == 4 &&
             (baseName.StartsWith("COM", StringComparison.Ordinal) ||
              baseName.StartsWith("LPT", StringComparison.Ordinal)) &&
             baseName[3] is >= '1' and <= '9'))
        {
            safeName = $"_{safeName}";
        }

        return safeName;
    }
}

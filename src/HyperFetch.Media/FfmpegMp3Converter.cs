using System.Globalization;

namespace HyperFetch.Media;

public sealed class FfmpegMp3Converter
{
    private static readonly int[] SupportedBitratesKbps = [128, 192, 256, 320];
    private readonly string _executablePath;
    private readonly IFfmpegProcessRunner _processRunner;

    public FfmpegMp3Converter(string executablePath, IFfmpegProcessRunner processRunner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public async Task<string> ConvertAsync(
        string inputPath,
        string destinationDirectory,
        string title,
        string artist,
        int bitrateKbps,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(artist);

        if (!SupportedBitratesKbps.Contains(bitrateKbps))
        {
            throw new ArgumentOutOfRangeException(nameof(bitrateKbps), "Débit MP3 autorisé : 128, 192, 256 ou 320 kbit/s.");
        }

        var fullInputPath = Path.GetFullPath(inputPath);
        if (!File.Exists(fullInputPath))
        {
            throw new FileNotFoundException("Le fichier audio source est introuvable.", fullInputPath);
        }

        var fullDestinationDirectory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullDestinationDirectory);
        var safeTitle = SanitizeFileName(title);
        var temporaryPath = Path.Combine(
            fullDestinationDirectory,
            $".{Guid.NewGuid():N}.part.mp3");

        try
        {
            await _processRunner.RunAsync(
                _executablePath,
                [
                    "-hide_banner",
                    "-loglevel", "error",
                    "-y",
                    "-i", fullInputPath,
                    "-vn",
                    "-codec:a", "libmp3lame",
                    "-b:a", $"{bitrateKbps.ToString(CultureInfo.InvariantCulture)}k",
                    "-metadata", $"title={LimitMetadata(title)}",
                    "-metadata", $"artist={LimitMetadata(artist)}",
                    "-id3v2_version", "3",
                    "-f", "mp3",
                    temporaryPath
                ],
                cancellationToken).ConfigureAwait(false);

            if (!File.Exists(temporaryPath))
            {
                throw new InvalidDataException("FFmpeg n’a pas créé le fichier MP3 attendu.");
            }

            return MoveToAvailablePath(temporaryPath, fullDestinationDirectory, safeTitle);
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

    private static string MoveToAvailablePath(string temporaryPath, string directory, string title)
    {
        for (var suffix = 0; ; suffix++)
        {
            var fileName = suffix == 0 ? $"{title}.mp3" : $"{title} ({suffix}).mp3";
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
            return "audio";
        }

        var baseName = Path.GetFileNameWithoutExtension(safeName).TrimEnd('.', ' ');
        if (IsReservedWindowsName(baseName))
        {
            safeName = $"_{safeName}";
        }

        return safeName;
    }

    private static string LimitMetadata(string value) =>
        new(value.Where(character => !char.IsControl(character)).Take(512).ToArray());

    private static bool IsReservedWindowsName(string name)
    {
        var normalized = name.TrimEnd('.', ' ').ToUpperInvariant();
        return normalized is "CON" or "PRN" or "AUX" or "NUL" ||
            (normalized.Length == 4 &&
             (normalized.StartsWith("COM", StringComparison.Ordinal) ||
              normalized.StartsWith("LPT", StringComparison.Ordinal)) &&
             normalized[3] is >= '1' and <= '9');
    }
}

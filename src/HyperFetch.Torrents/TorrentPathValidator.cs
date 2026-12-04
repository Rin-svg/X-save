namespace HyperFetch.Torrents;

public static class TorrentPathValidator
{
    public const long MaximumTorrentFileSizeBytes = 16 * 1024 * 1024;

    public static void ValidateTorrentFileSize(long length)
    {
        if (length <= 0 || length > MaximumTorrentFileSizeBytes)
        {
            throw new ArgumentException(
                $"Torrent refusé : sa taille doit être comprise entre 1 octet et {MaximumTorrentFileSizeBytes / 1024 / 1024} Mio.");
        }
    }

    public static void ValidateFilePaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Un fichier du torrent possède un chemin vide.");
            }

            var normalized = path.Replace('/', '\\');
            var segments = normalized.Split('\\');
            if (Path.IsPathRooted(path) ||
                normalized.StartsWith('\\') ||
                normalized.Contains(':', StringComparison.Ordinal) ||
                segments.Any(segment => segment is "" or "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.')))
            {
                throw new ArgumentException(
                    "Torrent refusé : un chemin de fichier tente de sortir du dossier de destination.",
                    nameof(paths));
            }

            var invalidCharacters = Path.GetInvalidFileNameChars();
            if (segments.Any(part =>
                    part.Length > 255 ||
                    part.Any(character =>
                        char.IsControl(character) ||
                        "<>\"|?*".IndexOf(character) >= 0 ||
                        invalidCharacters.Contains(character)) ||
                    IsReservedWindowsName(part)))
            {
                throw new ArgumentException("Torrent refusé : un nom de fichier contient des caractères interdits.", nameof(paths));
            }
        }
    }

    private static bool IsReservedWindowsName(string segment)
    {
        var basename = segment.Split('.')[0];
        return basename.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
               basename.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
               basename.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
               basename.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
               (basename.Length == 4 &&
                (basename.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                 basename.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
                basename[3] is >= '1' and <= '9');
    }
}

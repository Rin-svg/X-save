namespace HyperFetch.Torrents;

public static class TorrentPathValidator
{
    public static void ValidateFilePaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Un fichier du torrent possède un chemin vide.");
            }

            var normalized = path.Replace('/', '\\').TrimStart('.', ' ');
            if (normalized.StartsWith('\\') ||
                normalized.StartsWith(':') ||
                normalized.Contains(":\\", StringComparison.Ordinal) ||
                normalized.Split('\\').Contains("..", StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    "Torrent refusé : un chemin de fichier tente de sortir du dossier de destination.",
                    nameof(paths));
            }

            var invalidCharacters = Path.GetInvalidFileNameChars();
            if (normalized.Split('\\').Any(part => part.Any(invalidCharacters.Contains)))
            {
                throw new ArgumentException("Torrent refusé : un nom de fichier contient des caractères interdits.", nameof(paths));
            }
        }
    }
}

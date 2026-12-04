namespace HyperFetch.Core.Validation;

public static class SafePath
{
    private const string DefaultFileName = "download";

    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return DefaultFileName;

        // On garde seulement le dernier élément : "../../a.txt" devient "a.txt"
        name = name.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name
            .Where(c => !invalid.Contains(c) && !char.IsControl(c))
            .ToArray())
            .Trim()
            .TrimEnd('.');

        if (cleaned.Length > 200)
            cleaned = cleaned[..200];

        return cleaned.Length == 0 ? DefaultFileName : cleaned;
    }

    public static bool TryCombine(string allowedFolder, string? fileName, out string fullPath)
    {
        fullPath = string.Empty;

        var root = Path.GetFullPath(allowedFolder);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
            root += Path.DirectorySeparatorChar;

        var candidate = Path.GetFullPath(Path.Combine(root, SanitizeFileName(fileName)));

        // Le chemin final doit rester dans le dossier autorisé
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return false;

        fullPath = candidate;
        return true;
    }
}
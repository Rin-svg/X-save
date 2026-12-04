namespace HyperFetch.Core.Validation;

public static class UrlValidator
{
    public const int MaxLength = 2048;

    public static bool TryValidate(string? input, out Uri? uri, out string error)
    {
        uri = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "L'adresse est vide.";
            return false;
        }

        input = input.Trim();

        if (input.Length > MaxLength)
        {
            error = $"L'adresse est trop longue (maximum {MaxLength} caractères).";
            return false;
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var parsed))
        {
            error = "L'adresse n'est pas valide.";
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            error = "Seules les adresses http et https sont acceptées.";
            return false;
        }

        uri = parsed;
        error = string.Empty;
        return true;
    }
}
namespace HyperFetch.Core.Downloads;

public sealed record DownloadRequest(Uri Source, string DestinationDirectory, string? FileName = null)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(DestinationDirectory);

        if (!Source.IsAbsoluteUri ||
            (Source.Scheme != Uri.UriSchemeHttp && Source.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("La source doit être une URL HTTP ou HTTPS absolue.", nameof(Source));
        }

        if (FileName is not null && string.IsNullOrWhiteSpace(FileName))
        {
            throw new ArgumentException("Le nom de fichier ne peut pas être vide.", nameof(FileName));
        }
    }
}

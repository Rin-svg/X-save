using System.Net;
using System.Text.RegularExpressions;

namespace HyperFetch.Catalog;

internal sealed class CatalogHttpDocument(MemoryStream content, string? contentType, Uri finalUri) : IDisposable
{
    public MemoryStream Content { get; } = content;

    public string? ContentType { get; } = contentType;

    public Uri FinalUri { get; } = finalUri;

    public void Dispose() => Content.Dispose();
}

internal static partial class CatalogHttpReader
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    public static async Task<CatalogHttpDocument> ReadAsync(
        HttpClient httpClient,
        Uri sourceUri,
        int maximumResponseBytes,
        CancellationToken cancellationToken)
    {
        ValidateSourceUri(sourceUri);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, sourceUri);
            using var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is { } contentLength &&
                contentLength > maximumResponseBytes)
            {
                throw new CatalogSourceException("La réponse du catalogue dépasse la taille maximale autorisée.");
            }

            var finalUri = response.RequestMessage?.RequestUri ?? sourceUri;
            ValidateSourceUri(finalUri);
            await using var responseStream = await response.Content.ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            var content = await ReadBoundedAsync(
                responseStream,
                maximumResponseBytes,
                timeout.Token).ConfigureAwait(false);
            return new CatalogHttpDocument(content, response.Content.Headers.ContentType?.MediaType, finalUri);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CatalogSourceException("La source du catalogue a dépassé le délai maximal.");
        }
        catch (CatalogSourceException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException)
        {
            throw new CatalogSourceException("La source est illisible.", exception);
        }
    }

    public static void ValidateSourceUri(Uri sourceUri)
    {
        ArgumentNullException.ThrowIfNull(sourceUri);
        if (!sourceUri.IsAbsoluteUri ||
            (sourceUri.Scheme != Uri.UriSchemeHttp && sourceUri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(sourceUri.UserInfo))
        {
            throw new ArgumentException("La source doit être une URL HTTP(S) absolue sans identifiants.", nameof(sourceUri));
        }
    }

    public static string CleanText(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var withoutActiveContent = RemoveActiveContent(value);
        var withoutTags = MarkupRegex().Replace(withoutActiveContent, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        var normalized = WhitespaceRegex().Replace(decoded, " ").Trim();
        return normalized.Length <= maximumLength
            ? normalized
            : normalized[..maximumLength];
    }

    public static string RemoveActiveContent(string value) =>
        ActiveContentRegex().Replace(value, " ");

    private static async Task<MemoryStream> ReadBoundedAsync(
        Stream source,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var content = new MemoryStream(Math.Min(maximumBytes, 16 * 1024));
        var buffer = new byte[8192];
        try
        {
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    content.Position = 0;
                    return content;
                }

                if (content.Length + read > maximumBytes)
                {
                    throw new CatalogSourceException("La réponse du catalogue dépasse la taille maximale autorisée.");
                }

                await content.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            content.Dispose();
            throw;
        }
    }

    [GeneratedRegex(@"<(script|style|noscript)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ActiveContentRegex();

    [GeneratedRegex("<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex MarkupRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}

using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using HyperFetch.Core.Catalog;

namespace HyperFetch.Catalog;

public sealed partial class RssAtomCatalogSource : ICatalogSource
{
    public const int DefaultMaximumResponseBytes = 2 * 1024 * 1024;
    private const int MaximumEntries = 500;
    private const int MaximumTextLength = 2000;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    private readonly HttpClient _httpClient;
    private readonly int _maximumResponseBytes;

    public RssAtomCatalogSource(HttpClient httpClient, int maximumResponseBytes = DefaultMaximumResponseBytes)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (maximumResponseBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumResponseBytes));
        }

        _maximumResponseBytes = maximumResponseBytes;
    }

    public async Task<IReadOnlyList<CatalogEntry>> ReadAsync(
        Uri sourceUri,
        CancellationToken cancellationToken = default)
    {
        ValidateSourceUri(sourceUri);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, sourceUri);
            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength is > 0 and var contentLength &&
                contentLength > _maximumResponseBytes)
            {
                throw new CatalogSourceException("La réponse du catalogue dépasse la taille maximale autorisée.");
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            using var boundedContent = await ReadBoundedAsync(
                responseStream,
                _maximumResponseBytes,
                timeout.Token).ConfigureAwait(false);

            using var reader = XmlReader.Create(boundedContent, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = _maximumResponseBytes,
                MaxCharactersFromEntities = 0
            });
            var document = XDocument.Load(reader, LoadOptions.None);
            return ParseEntries(document, sourceUri);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CatalogSourceException("La source du catalogue a dépassé le délai maximal.");
        }
        catch (CatalogSourceException)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or XmlException or
                                           InvalidOperationException)
        {
            throw new CatalogSourceException("La source est illisible.", exception);
        }
    }

    private static IReadOnlyList<CatalogEntry> ParseEntries(XDocument document, Uri sourceUri)
    {
        var root = document.Root
            ?? throw new CatalogSourceException("La source est illisible : document XML vide.");
        var elements = root.Descendants()
            .Where(element => element.Name.LocalName is "item" or "entry")
            .Take(MaximumEntries + 1)
            .ToArray();

        if (elements.Length > MaximumEntries)
        {
            throw new CatalogSourceException("Le catalogue contient trop d’entrées.");
        }

        if (elements.Length == 0)
        {
            throw new CatalogSourceException("La source est illisible : aucun élément RSS ou Atom trouvé.");
        }

        return elements.Select(element => ParseEntry(element, sourceUri)).ToArray();
    }

    private static CatalogEntry ParseEntry(XElement element, Uri sourceUri)
    {
        var title = CleanText(GetChildText(element, "title"));
        var description = CleanText(
            GetChildText(element, "description") ??
            GetChildText(element, "summary") ??
            GetChildText(element, "content"));
        var publishedAt = ParseDate(
            GetChildText(element, "pubDate") ??
            GetChildText(element, "published") ??
            GetChildText(element, "updated"));
        var links = new List<CatalogLink>();

        foreach (var linkElement in element.Elements().Where(child => child.Name.LocalName == "link"))
        {
            var rawUri = (string?)linkElement.Attribute("href") ?? linkElement.Value;
            var relation = (string?)linkElement.Attribute("rel");
            var mediaType = (string?)linkElement.Attribute("type");
            var size = ParseSize((string?)linkElement.Attribute("length"));
            AddLink(links, rawUri, sourceUri, relation, mediaType, size);
        }

        foreach (var enclosure in element.Elements().Where(child => child.Name.LocalName == "enclosure"))
        {
            AddLink(
                links,
                (string?)enclosure.Attribute("url"),
                sourceUri,
                "enclosure",
                (string?)enclosure.Attribute("type"),
                ParseSize((string?)enclosure.Attribute("length")));
        }

        foreach (var child in element.Elements().Where(child =>
                     child.Name.LocalName is "magnetURI" or "magnetUri" or "torrent" or "download"))
        {
            AddLink(links, child.Value, sourceUri, child.Name.LocalName, null, null);
        }

        return new CatalogEntry(
            string.IsNullOrWhiteSpace(title) ? "Sans titre" : title,
            description,
            publishedAt,
            links.DistinctBy(link => link.Uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static void AddLink(
        ICollection<CatalogLink> links,
        string? rawUri,
        Uri sourceUri,
        string? relation,
        string? mediaType,
        long? sizeBytes)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return;
        }

        rawUri = WebUtility.HtmlDecode(rawUri.Trim());
        if (!Uri.TryCreate(sourceUri, rawUri, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps &&
             !uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var kind = uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase)
            ? CatalogLinkKind.Magnet
            : IsTorrentLink(uri, relation, mediaType)
                ? CatalogLinkKind.TorrentFile
                : relation is "enclosure" or "download" || IsDownloadLink(uri, mediaType)
                    ? CatalogLinkKind.HttpDownload
                    : CatalogLinkKind.WebPage;
        links.Add(new CatalogLink(uri, kind, sizeBytes));
    }

    private static bool IsTorrentLink(Uri uri, string? relation, string? mediaType) =>
        string.Equals(relation, "torrent", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "application/x-bittorrent", StringComparison.OrdinalIgnoreCase) ||
        uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

    private static bool IsDownloadLink(Uri uri, string? mediaType) =>
        mediaType?.StartsWith("application/", StringComparison.OrdinalIgnoreCase) == true ||
        Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is
            ".7z" or ".zip" or ".rar" or ".tar" or ".gz" or ".iso" or ".exe" or ".msi";

    private static string? GetChildText(XElement element, string localName) =>
        element.Elements()
            .FirstOrDefault(child => child.Name.LocalName == localName)
            ?.Value;

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;

    private static long? ParseSize(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= 0
            ? size
            : null;

    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var withoutActiveContent = ActiveContentRegex().Replace(value, " ");
        var withoutTags = MarkupRegex().Replace(withoutActiveContent, " ");
        var decoded = WebUtility.HtmlDecode(withoutTags);
        var normalized = WhitespaceRegex().Replace(decoded, " ").Trim();
        return normalized.Length <= MaximumTextLength
            ? normalized
            : normalized[..MaximumTextLength];
    }

    private static async Task<MemoryStream> ReadBoundedAsync(
        Stream source,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var content = new MemoryStream(Math.Min(maximumBytes, 16 * 1024));
        var buffer = new byte[8192];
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
                content.Dispose();
                throw new CatalogSourceException("La réponse du catalogue dépasse la taille maximale autorisée.");
            }

            await content.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
    }

    private static void ValidateSourceUri(Uri sourceUri)
    {
        ArgumentNullException.ThrowIfNull(sourceUri);
        if (!sourceUri.IsAbsoluteUri ||
            (sourceUri.Scheme != Uri.UriSchemeHttp && sourceUri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(sourceUri.UserInfo))
        {
            throw new ArgumentException("La source doit être une URL HTTP(S) absolue sans identifiants.", nameof(sourceUri));
        }
    }

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ActiveContentRegex();

    [GeneratedRegex("<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex MarkupRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}

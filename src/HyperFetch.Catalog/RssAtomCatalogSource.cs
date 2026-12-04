using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using HyperFetch.Core.Catalog;

namespace HyperFetch.Catalog;

public sealed class RssAtomCatalogSource : ICatalogSource
{
    public const int DefaultMaximumResponseBytes = 2 * 1024 * 1024;
    private const int MaximumEntries = 500;
    private const int MaximumTextLength = 2000;
    private readonly HttpClient _httpClient;
    private readonly int _maximumResponseBytes;

    public string Name => "RSS / Atom";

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
        try
        {
            using var response = await CatalogHttpReader.ReadAsync(
                _httpClient,
                sourceUri,
                _maximumResponseBytes,
                cancellationToken).ConfigureAwait(false);

            using var reader = XmlReader.Create(response.Content, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = _maximumResponseBytes,
                MaxCharactersFromEntities = 0
            });
            var document = XDocument.Load(reader, LoadOptions.None);
            return ParseEntries(document, response.FinalUri);
        }
        catch (CatalogSourceException)
        {
            throw;
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException)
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
        var title = CatalogHttpReader.CleanText(GetChildText(element, "title"), MaximumTextLength);
        var description = CatalogHttpReader.CleanText(
            GetChildText(element, "description") ??
            GetChildText(element, "summary") ??
            GetChildText(element, "content"),
            MaximumTextLength);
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
            var size = CatalogLinkParser.ParseSize((string?)linkElement.Attribute("length"));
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
                CatalogLinkParser.ParseSize((string?)enclosure.Attribute("length")));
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

        if (CatalogLinkParser.TryParse(
                rawUri,
                sourceUri,
                relation,
                mediaType,
                sizeBytes,
                out var link))
        {
            links.Add(link!);
        }
    }

    private static string? GetChildText(XElement element, string localName) =>
        element.Elements()
            .FirstOrDefault(child => child.Name.LocalName == localName)
            ?.Value;

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date
            : null;
}

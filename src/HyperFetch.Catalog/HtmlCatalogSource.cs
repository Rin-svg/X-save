using System.Text.RegularExpressions;
using HyperFetch.Core.Catalog;

namespace HyperFetch.Catalog;

public sealed partial class HtmlCatalogSource : ICatalogSource
{
    private const int MaximumEntries = 500;
    private const int MaximumTextLength = 2000;
    private readonly HttpClient _httpClient;
    private readonly int _maximumResponseBytes;

    public HtmlCatalogSource(
        HttpClient httpClient,
        int maximumResponseBytes = RssAtomCatalogSource.DefaultMaximumResponseBytes)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        if (maximumResponseBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumResponseBytes));
        }

        _maximumResponseBytes = maximumResponseBytes;
    }

    public string Name => "Page HTML";

    public async Task<IReadOnlyList<CatalogEntry>> ReadAsync(
        Uri sourceUri,
        CancellationToken cancellationToken = default)
    {
        using var response = await CatalogHttpReader.ReadAsync(
            _httpClient,
            sourceUri,
            _maximumResponseBytes,
            cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(response.Content);
        var html = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        var anchors = AnchorRegex().Matches(CatalogHttpReader.RemoveActiveContent(html));
        var entries = new List<CatalogEntry>(Math.Min(anchors.Count, MaximumEntries));
        var seenUris = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match anchor in anchors)
        {
            if (entries.Count == MaximumEntries)
            {
                throw new CatalogSourceException("Le catalogue contient trop de liens.");
            }

            var attributes = ParseAttributes(anchor.Groups["attributes"].Value);
            if (!attributes.TryGetValue("href", out var href))
            {
                continue;
            }

            var title = CatalogHttpReader.CleanText(
                attributes.GetValueOrDefault("title") ?? anchor.Groups["text"].Value,
                MaximumTextLength);
            if (string.IsNullOrWhiteSpace(title))
            {
                title = "Lien sans titre";
            }

            var relation = IsDownloadAnchor(attributes, title) ? "download" : attributes.GetValueOrDefault("rel");
            var size = CatalogLinkParser.ParseSize(
                attributes.GetValueOrDefault("data-size-bytes") ??
                attributes.GetValueOrDefault("data-size"));
            if (!CatalogLinkParser.TryParse(
                    href,
                    response.FinalUri,
                    relation,
                    attributes.GetValueOrDefault("type"),
                    size,
                    out var link) ||
                !seenUris.Add(link!.Uri.AbsoluteUri))
            {
                continue;
            }

            entries.Add(new CatalogEntry(
                title,
                CatalogHttpReader.CleanText(attributes.GetValueOrDefault("aria-label"), MaximumTextLength),
                null,
                [link]));
        }

        if (entries.Count == 0)
        {
            throw new CatalogSourceException("La source est illisible : aucun lien exploitable trouvé dans la page.");
        }

        return entries;
    }

    private static bool IsDownloadAnchor(IReadOnlyDictionary<string, string> attributes, string title)
    {
        if (attributes.ContainsKey("download"))
        {
            return true;
        }

        var marker = string.Join(
            ' ',
            title,
            attributes.GetValueOrDefault("class"),
            attributes.GetValueOrDefault("rel"));
        return marker.Contains("download", StringComparison.OrdinalIgnoreCase) ||
               marker.Contains("télécharger", StringComparison.OrdinalIgnoreCase) ||
               marker.Contains("torrent", StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> ParseAttributes(string attributes)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in AttributeRegex().Matches(attributes))
        {
            var value = attribute.Groups["double"].Success
                ? attribute.Groups["double"].Value
                : attribute.Groups["single"].Success
                    ? attribute.Groups["single"].Value
                    : attribute.Groups["unquoted"].Value;
            result.TryAdd(attribute.Groups["name"].Value, value);
        }

        return result;
    }

    [GeneratedRegex(@"<a\b(?<attributes>[^>]*)>(?<text>.*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AnchorRegex();

    [GeneratedRegex(
        """(?<name>[^\s=/>]+)(?:\s*=\s*(?:"(?<double>[^"]*)"|'(?<single>[^']*)'|(?<unquoted>[^\s>]+)))?""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AttributeRegex();
}

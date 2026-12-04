namespace HyperFetch.Core.Catalog;

public enum CatalogLinkKind
{
    WebPage,
    HttpDownload,
    TorrentFile,
    Magnet
}

public sealed record CatalogLink(Uri Uri, CatalogLinkKind Kind, long? SizeBytes = null);

public sealed record CatalogEntry(
    string Title,
    string Description,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<CatalogLink> Links);

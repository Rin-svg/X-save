namespace HyperFetch.Core.Catalog;

public enum CatalogLinkKind
{
    WebPage,
    HttpDownload,
    TorrentFile,
    Magnet
}

public sealed record CatalogLink(Uri Uri, CatalogLinkKind Kind, long? SizeBytes = null)
{
    public string DisplayName
    {
        get
        {
            var kind = Kind switch
            {
                CatalogLinkKind.HttpDownload => "Téléchargement HTTP",
                CatalogLinkKind.TorrentFile => "Fichier torrent",
                CatalogLinkKind.Magnet => "Lien magnet",
                _ => "Page web"
            };
            var size = SizeBytes is { } bytes ? $" · {bytes:N0} o" : string.Empty;
            return $"{kind}{size} · {Uri}";
        }
    }
}

public sealed record CatalogEntry(
    string Title,
    string Description,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<CatalogLink> Links);

using System.Globalization;
using System.Net;
using HyperFetch.Core.Catalog;

namespace HyperFetch.Catalog;

internal static class CatalogLinkParser
{
    public static bool TryParse(
        string? rawUri,
        Uri sourceUri,
        string? relation,
        string? mediaType,
        long? sizeBytes,
        out CatalogLink? link)
    {
        link = null;
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return false;
        }

        rawUri = WebUtility.HtmlDecode(rawUri.Trim());
        if (!Uri.TryCreate(sourceUri, rawUri, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps &&
             !uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var kind = uri.Scheme.Equals("magnet", StringComparison.OrdinalIgnoreCase)
            ? CatalogLinkKind.Magnet
            : IsTorrentLink(uri, relation, mediaType)
                ? CatalogLinkKind.TorrentFile
                : relation is "enclosure" or "download" || IsDownloadLink(uri, mediaType)
                    ? CatalogLinkKind.HttpDownload
                    : CatalogLinkKind.WebPage;

        link = new CatalogLink(uri, kind, sizeBytes);
        return true;
    }

    public static long? ParseSize(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size >= 0
            ? size
            : null;

    private static bool IsTorrentLink(Uri uri, string? relation, string? mediaType) =>
        string.Equals(relation, "torrent", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mediaType, "application/x-bittorrent", StringComparison.OrdinalIgnoreCase) ||
        uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

    private static bool IsDownloadLink(Uri uri, string? mediaType) =>
        mediaType?.StartsWith("application/", StringComparison.OrdinalIgnoreCase) == true ||
        Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is
            ".7z" or ".zip" or ".rar" or ".tar" or ".gz" or ".iso" or ".exe" or ".msi";
}

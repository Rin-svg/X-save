using System.Net.Http;

namespace HyperFetch.Core;

public enum RoutedKind { Http, Media, TorrentMagnet, TorrentFile, Reject }

public sealed record RouteResult(RoutedKind Kind, string? Reason = null);

public static class LinkRouter
{
    private static readonly HttpClient Probe = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 12,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public static async Task<RouteResult> RouteAsync(string raw, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new(RoutedKind.Reject, "URL vide");

        var url = raw.Trim();

        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return new(RoutedKind.TorrentMagnet);

        if (url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            return new(RoutedKind.TorrentFile);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new(RoutedKind.Reject, "Schéma non supporté");

        if (IsMediaHost(uri))
            return new(RoutedKind.Media);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, uri);
            using var resp = await Probe.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            var mt = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (mt.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                mt.Contains("application/xhtml", StringComparison.OrdinalIgnoreCase))
            {
                if (LooksLikeMediaPage(uri))
                    return new(RoutedKind.Media);
                return new(RoutedKind.Reject,
                    "Réponse HTML reçue – ce n’est pas un fichier direct. Utilisez l’onglet YouTube / Média.");
            }
        }
        catch { /* laisse passer vers HTTP */ }

        return new(RoutedKind.Http);
    }

    private static bool IsMediaHost(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        return host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be"
            or "music.youtube.com" or "vimeo.com" or "www.vimeo.com"
            or "dailymotion.com" or "www.dailymotion.com"
            or "twitch.tv" or "www.twitch.tv" or "tiktok.com" or "www.tiktok.com"
            or "soundcloud.com" or "www.soundcloud.com" or "bilibili.com" or "www.bilibili.com";
    }

    private static bool LooksLikeMediaPage(Uri uri) =>
        uri.AbsolutePath.Contains("/watch", StringComparison.OrdinalIgnoreCase) ||
        uri.AbsolutePath.Contains("/video", StringComparison.OrdinalIgnoreCase) ||
        uri.Query.Contains("v=", StringComparison.OrdinalIgnoreCase) ||
        uri.Query.Contains("list=", StringComparison.OrdinalIgnoreCase);
}

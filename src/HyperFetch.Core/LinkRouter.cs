// HyperFetch.Core/LinkRouter.cs
using System.Net.Http;

namespace HyperFetch.Core;

public enum RoutedKind { Http, Media, TorrentMagnet, TorrentFile, Reject,
    RejectHtml
}

public sealed record RouteResult(RoutedKind Kind, string? Reason = null);

public static class LinkRouter
{
    private static readonly HttpClient Probe = Create();

    private static HttpClient Create()
    {
        var h = new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 12, ConnectTimeout = TimeSpan.FromSeconds(12) };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return c;
    }

    public static async Task<RouteResult> RouteAsync(string raw, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new(RoutedKind.Reject, "URL vide");
        var url = raw.Trim();
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) return new(RoutedKind.TorrentMagnet);
        if (url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) return new(RoutedKind.TorrentFile);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new(RoutedKind.Reject, "Schéma non supporté");
        if (IsMediaHost(uri)) return new(RoutedKind.Media);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, uri);
            using var resp = await Probe.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            var mt = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (mt.Contains("text/html", StringComparison.OrdinalIgnoreCase) || mt.Contains("application/xhtml", StringComparison.OrdinalIgnoreCase))
            {
                if (IsMediaHost(uri) || LooksLikeMedia(uri)) return new(RoutedKind.Media);
                return new(RoutedKind.Reject, "Réponse HTML – pas un fichier direct. Utilisez YouTube / Média.");
            }
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }

        return new(RoutedKind.Http);
    }

    private static bool IsMediaHost(Uri u)
    {
        var h = u.Host.ToLowerInvariant();
        return h is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "music.youtube.com"
            or "vimeo.com" or "www.vimeo.com" or "dailymotion.com" or "www.dailymotion.com"
            or "twitch.tv" or "www.twitch.tv" or "tiktok.com" or "www.tiktok.com"
            or "soundcloud.com" or "www.soundcloud.com" or "bilibili.com" or "www.bilibili.com";
    }

    private static bool LooksLikeMedia(Uri u) =>
        u.AbsolutePath.Contains("/watch", StringComparison.OrdinalIgnoreCase) ||
        u.AbsolutePath.Contains("/video", StringComparison.OrdinalIgnoreCase) ||
        u.Query.Contains("v=", StringComparison.OrdinalIgnoreCase) ||
        u.Query.Contains("list=", StringComparison.OrdinalIgnoreCase);
}

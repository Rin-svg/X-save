// HyperFetch.Core/LinkRouter.cs
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Core.Torrents;

namespace HyperFetch.Core;

public enum RoutedKind
{
    Http,
    Media,
    TorrentMagnet,
    TorrentFile,
    RejectHtml
}

public sealed record RouteResult(RoutedKind Kind, string? Reason = null);

public static class LinkRouter
{
    private static readonly HttpClient ProbeClient = CreateProbeClient();

    private static HttpClient CreateProbeClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 12,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public static async Task<RouteResult> RouteAsync(string rawUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return new RouteResult(RoutedKind.RejectHtml, "URL vide");

        var url = rawUrl.Trim();

        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return new RouteResult(RoutedKind.TorrentMagnet);

        if (url.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(url, UriKind.Absolute, out _))
            return new RouteResult(RoutedKind.TorrentFile);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return new RouteResult(RoutedKind.RejectHtml, "Schéma non supporté");

        if (IsSupportedMediaHost(uri))
            return new RouteResult(RoutedKind.Media);

        // Probe Content-Type
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, uri);
            using var resp = await ProbeClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("application/xhtml", StringComparison.OrdinalIgnoreCase))
            {
                if (IsSupportedMediaHost(uri) || LooksLikeMediaPage(uri))
                    return new RouteResult(RoutedKind.Media);
                return new RouteResult(RoutedKind.RejectHtml,
                    "Réponse HTML reçue – ce n’est pas un fichier direct. Utilisez l’onglet YouTube / Média.");
            }
        }
        catch (HttpRequestException)
        {
            // network error → let HttpEngine handle
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // timeout → let HttpEngine handle
        }

        return new RouteResult(RoutedKind.Http);
    }

    private static bool IsSupportedMediaHost(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        return host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or
               "music.youtube.com" or "vimeo.com" or "www.vimeo.com" or
               "dailymotion.com" or "www.dailymotion.com" or
               "twitch.tv" or "www.twitch.tv" or "tiktok.com" or "www.tiktok.com" or
               "soundcloud.com" or "www.soundcloud.com" or "bilibili.com" or "www.bilibili.com";
    }

    private static bool LooksLikeMediaPage(Uri uri)
    {
        var path = uri.AbsolutePath.ToLowerInvariant();
        var query = uri.Query.ToLowerInvariant();
        return path.Contains("/watch") || path.Contains("/video") || path.Contains("/embed") ||
               query.Contains("v=") || query.Contains("list=");
    }
}

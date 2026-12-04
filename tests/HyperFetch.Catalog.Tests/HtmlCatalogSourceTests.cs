using System.Net;
using System.Text;
using HyperFetch.Catalog;
using HyperFetch.Core.Catalog;

namespace HyperFetch.Catalog.Tests;

public sealed class HtmlCatalogSourceTests
{
    private static readonly Uri SourceUri = new("https://catalog.example.test/games/index.html");

    [Fact]
    public async Task ReadAsync_ExtractsDownloadTorrentAndMagnetLinks()
    {
        const string html = """
            <!doctype html>
            <html>
              <head><title>Catalog</title><script>doNotShow()</script></head>
              <body>
                <a class="download-button" href="../files/game.zip" data-size-bytes="2048">Download <b>game</b></a>
                <a href="/files/game.torrent">Torrent</a>
                <a href="magnet:?xt=urn:btih:0123456789012345678901234567890123456789">Magnet</a>
                <a href="javascript:alert(1)">Unsafe</a>
                <a href="https://user:password@catalog.example.test/archive.iso">Credentials</a>
                <a href="../files/game.zip">Duplicate</a>
              </body>
            </html>
            """;
        using var client = CreateClient(html);
        var source = new HtmlCatalogSource(client);

        var entries = await source.ReadAsync(SourceUri);

        Assert.Equal("Page HTML", source.Name);
        Assert.Equal(3, entries.Count);
        Assert.Collection(
            entries,
            download =>
            {
                Assert.Equal("Download game", download.Title);
                var link = Assert.Single(download.Links);
                Assert.Equal(CatalogLinkKind.HttpDownload, link.Kind);
                Assert.Equal(new Uri("https://catalog.example.test/files/game.zip"), link.Uri);
                Assert.Equal(2048, link.SizeBytes);
            },
            torrent => Assert.Equal(CatalogLinkKind.TorrentFile, Assert.Single(torrent.Links).Kind),
            magnet => Assert.Equal(CatalogLinkKind.Magnet, Assert.Single(magnet.Links).Kind));
    }

    [Fact]
    public async Task ReadAsync_RejectsPageWithoutUsableLinks()
    {
        using var client = CreateClient("<html><a href='javascript:alert(1)'>unsafe</a></html>");
        var source = new HtmlCatalogSource(client);

        var exception = await Assert.ThrowsAsync<CatalogSourceException>(
            () => source.ReadAsync(SourceUri));

        Assert.Contains("aucun lien exploitable", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadAsync_EnforcesResponseSizeLimit()
    {
        using var client = CreateClient($"<a href='/file.zip'>{new string('x', 2048)}</a>");
        var source = new HtmlCatalogSource(client, maximumResponseBytes: 512);

        var exception = await Assert.ThrowsAsync<CatalogSourceException>(
            () => source.ReadAsync(SourceUri));

        Assert.Contains("taille maximale", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadAsync_RejectsMoreThanMaximumEntries()
    {
        var html = string.Concat(Enumerable.Range(0, 501)
            .Select(index => $"<a href='/games/{index}'>Game {index}</a>"));
        using var client = CreateClient(html);
        var source = new HtmlCatalogSource(client);

        var exception = await Assert.ThrowsAsync<CatalogSourceException>(
            () => source.ReadAsync(SourceUri));

        Assert.Contains("trop de liens", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateClient(string content) =>
        new(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "text/html")
        }));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

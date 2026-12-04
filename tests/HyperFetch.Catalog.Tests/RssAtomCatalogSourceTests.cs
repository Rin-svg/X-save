using System.Net;
using HyperFetch.Catalog;
using HyperFetch.Core.Catalog;

namespace HyperFetch.Catalog.Tests;

public sealed class RssAtomCatalogSourceTests
{
    private static readonly Uri SourceUri = new("https://feeds.example.test/catalog.xml");

    [Fact]
    public async Task ReadAsync_ParsesRssEntriesAndSafeLinks()
    {
        const string feed = """
            <?xml version="1.0"?>
            <rss version="2.0">
              <channel>
                <item>
                  <title>Example &amp; More</title>
                  <description><![CDATA[<p>Useful <b>description</b></p><script>doNotShow()</script>]]></description>
                  <pubDate>Wed, 03 Dec 2025 12:00:00 GMT</pubDate>
                  <link>https://feeds.example.test/item/1</link>
                  <enclosure url="https://cdn.example.test/archive.7z" length="4096" type="application/x-7z-compressed" />
                  <enclosure url="magnet:?xt=urn:btih:0123456789012345678901234567890123456789" type="application/x-bittorrent" />
                  <enclosure url="javascript:alert(1)" type="text/html" />
                </item>
              </channel>
            </rss>
            """;
        using var client = CreateClient(feed);
        var source = new RssAtomCatalogSource(client);

        var entries = await source.ReadAsync(SourceUri);

        var entry = Assert.Single(entries);
        Assert.Equal("Example & More", entry.Title);
        Assert.Equal("Useful description", entry.Description);
        Assert.Equal(new DateTimeOffset(2025, 12, 3, 12, 0, 0, TimeSpan.Zero), entry.PublishedAt);
        Assert.Collection(
            entry.Links,
            page => Assert.Equal(CatalogLinkKind.WebPage, page.Kind),
            download =>
            {
                Assert.Equal(CatalogLinkKind.HttpDownload, download.Kind);
                Assert.Equal(4096, download.SizeBytes);
            },
            magnet => Assert.Equal(CatalogLinkKind.Magnet, magnet.Kind));
    }

    [Fact]
    public async Task ReadAsync_ParsesAtomEnclosureAsTorrent()
    {
        const string feed = """
            <?xml version="1.0"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <title>Linux image</title>
                <summary>Test feed entry</summary>
                <link rel="enclosure" href="/files/linux.torrent" type="application/x-bittorrent" length="512" />
              </entry>
            </feed>
            """;
        using var client = CreateClient(feed);
        var source = new RssAtomCatalogSource(client);

        var entry = Assert.Single(await source.ReadAsync(SourceUri));

        var link = Assert.Single(entry.Links);
        Assert.Equal(CatalogLinkKind.TorrentFile, link.Kind);
        Assert.Equal(new Uri("https://feeds.example.test/files/linux.torrent"), link.Uri);
        Assert.Equal(512, link.SizeBytes);
    }

    [Fact]
    public async Task ReadAsync_RejectsMalformedXmlWithReadableError()
    {
        using var client = CreateClient("<rss><channel><item></channel></rss>");
        var source = new RssAtomCatalogSource(client);

        var exception = await Assert.ThrowsAsync<CatalogSourceException>(
            () => source.ReadAsync(SourceUri));

        Assert.Equal("La source est illisible.", exception.Message);
        Assert.IsType<System.Xml.XmlException>(exception.InnerException);
    }

    [Fact]
    public async Task ReadAsync_RejectsOversizedResponseWithoutContentLength()
    {
        var content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(
            "<rss><channel><item><title>" + new string('x', 2048) + "</title></item></channel></rss>"));
        content.Headers.ContentLength = null;
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content
        }));
        var source = new RssAtomCatalogSource(client, maximumResponseBytes: 512);

        var exception = await Assert.ThrowsAsync<CatalogSourceException>(
            () => source.ReadAsync(SourceUri));

        Assert.Contains("taille maximale", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadAsync_RejectsExternalEntities()
    {
        const string feed = """
            <!DOCTYPE rss [<!ENTITY xxe SYSTEM "file:///windows/win.ini">]>
            <rss><channel><item><title>&xxe;</title></item></channel></rss>
            """;
        using var client = CreateClient(feed);
        var source = new RssAtomCatalogSource(client);

        var exception = await Assert.ThrowsAsync<CatalogSourceException>(
            () => source.ReadAsync(SourceUri));

        Assert.Equal("La source est illisible.", exception.Message);
    }

    [Theory]
    [InlineData("file:///C:/catalog.xml")]
    [InlineData("https://user:password@feeds.example.test/catalog.xml")]
    public async Task ReadAsync_RejectsUnsafeSourceUri(string uri)
    {
        using var client = CreateClient("<rss><channel><item><title>ok</title></item></channel></rss>");
        var source = new RssAtomCatalogSource(client);

        await Assert.ThrowsAsync<ArgumentException>(() => source.ReadAsync(new Uri(uri)));
    }

    private static HttpClient CreateClient(string content) =>
        new(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(content)
        }));

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

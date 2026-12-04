using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using HyperFetch.Catalog;
using HyperFetch.Core.AI;
using HyperFetch.Core.Catalog;
using HyperFetch.Core.Downloads;
using HyperFetch.Core.Media;
using HyperFetch.Core.Sharing;
using HyperFetch.Core.Torrents;
using HyperFetch.Downloads;
using HyperFetch.Infrastructure;
using HyperFetch.Media;
using HyperFetch.UI;
using HyperFetch.UI.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyperFetch.UI.Tests;

public sealed class CatalogEndToEndTests
{
    [Fact]
    public async Task MainViewModel_AddDownloadCommandRoutesYoutubeLinksToMediaTab()
    {
        using var httpClient = new HttpClient();
        var viewModel = CreateMainViewModel(
            [new RssAtomCatalogSource(httpClient)],
            new RecordingTorrentService(),
            httpClient,
            new AvailableMediaCatalog());

        try
        {
            viewModel.Url = "https://youtu.be/5dRZdyCwlcQ?si=7vXsZQl4RvTs2JXi";
            await viewModel.AddDownloadCommand.ExecuteAsync(null);

            Assert.Empty(viewModel.Downloads);
            Assert.Equal(1, viewModel.SelectedTabIndex);
            Assert.Equal(
                "https://youtu.be/5dRZdyCwlcQ?si=7vXsZQl4RvTs2JXi",
                viewModel.MediaDownload.MediaUrl);
            Assert.Empty(viewModel.Url);
            Assert.Equal("Test video", viewModel.MediaDownload.CurrentVideo?.Title);
        }
        finally
        {
            await viewModel.StopAsync();
        }
    }

    [Fact]
    public async Task MainViewModel_AddDownloadCommandLoadsYoutubePlaylistForSelection()
    {
        using var httpClient = new HttpClient();
        var viewModel = CreateMainViewModel(
            [new RssAtomCatalogSource(httpClient)],
            new RecordingTorrentService(),
            httpClient,
            new AvailableMediaCatalog());

        try
        {
            viewModel.Url = "https://youtube.com/playlist?list=PLh_6Ban_akQWfoMaSGgAkfyuKYrwUMdUI&si=jtGUQE-8iH0O1gQm";
            await viewModel.AddDownloadCommand.ExecuteAsync(null);

            Assert.Empty(viewModel.Downloads);
            Assert.Equal(1, viewModel.SelectedTabIndex);
            Assert.True(viewModel.MediaDownload.IsPlaylistMode);
            Assert.Equal(2, viewModel.MediaDownload.PlaylistVideos.Count);
            Assert.Equal(2, viewModel.MediaDownload.SelectedPlaylistVideoCount);
            Assert.Contains("2 vidéo(s) chargée(s)", viewModel.MediaDownload.MediaStatus);

            viewModel.MediaDownload.DeselectAllPlaylistVideosCommand.Execute(null);
            Assert.Equal(0, viewModel.MediaDownload.SelectedPlaylistVideoCount);
            Assert.False(viewModel.MediaDownload.DownloadPlaylistCommand.CanExecute(null));

            viewModel.MediaDownload.SelectAllPlaylistVideosCommand.Execute(null);
            Assert.Equal(2, viewModel.MediaDownload.SelectedPlaylistVideoCount);
            Assert.True(viewModel.MediaDownload.DownloadPlaylistCommand.CanExecute(null));
        }
        finally
        {
            await viewModel.StopAsync();
        }
    }

    [Fact]
    public async Task MainViewModel_AiRequestWithPlaylistLinkHandsOffToMediaDownloader()
    {
        using var httpClient = new HttpClient();
        var viewModel = CreateMainViewModel(
            [new RssAtomCatalogSource(httpClient)],
            new RecordingTorrentService(),
            httpClient,
            new AvailableMediaCatalog());

        try
        {
            viewModel.AiPrompt = "Télécharge cette playlist : https://youtube.com/playlist?list=PLh_6Ban_akQWfoMaSGgAkfyuKYrwUMdUI";
            await viewModel.AskLocalAiCommand.ExecuteAsync(null);

            Assert.Equal(1, viewModel.SelectedTabIndex);
            Assert.True(viewModel.MediaDownload.IsPlaylistMode);
            Assert.Equal(2, viewModel.MediaDownload.PlaylistVideos.Count);
            Assert.Contains("transmis au téléchargeur", viewModel.AiResponse);
        }
        finally
        {
            await viewModel.StopAsync();
        }
    }

    [Fact]
    public async Task MainViewModel_LoadsLocalRssAndRoutesHttpAndMagnetLinks()
    {
        const string feed = """
            <?xml version="1.0"?>
            <rss version="2.0">
              <channel>
                <item>
                  <title>Local test release</title>
                  <description>Served over loopback HTTP</description>
                  <enclosure url="https://downloads.example.test/release.zip"
                             length="1024" type="application/zip" />
                  <enclosure url="magnet:?xt=urn:btih:0123456789012345678901234567890123456789"
                             type="application/x-bittorrent" />
                </item>
              </channel>
            </rss>
            """;

        await using var server = new LoopbackHttpServer(feed, "application/rss+xml");
        using var httpClient = new HttpClient();
        var torrentService = new RecordingTorrentService();
        var viewModel = CreateMainViewModel(
            [new RssAtomCatalogSource(httpClient), new HtmlCatalogSource(httpClient)],
            torrentService,
            httpClient);

        try
        {
            viewModel.Catalog.SourceUrl = server.SourceUri.AbsoluteUri;
            await viewModel.Catalog.LoadSourceCommand.ExecuteAsync(CancellationToken.None);

            var entry = Assert.Single(viewModel.Catalog.Entries);
            Assert.Equal("Local test release", entry.Title);

            var httpLink = Assert.Single(entry.Links, link => link.Kind == CatalogLinkKind.HttpDownload);
            viewModel.Catalog.SelectedEntry = entry;
            viewModel.Catalog.SelectedLink = httpLink;
            await viewModel.Catalog.UseSelectedLinkCommand.ExecuteAsync(CancellationToken.None);
            Assert.Equal(httpLink.Uri, Assert.Single(viewModel.Downloads).Request.Source);

            var magnetLink = Assert.Single(entry.Links, link => link.Kind == CatalogLinkKind.Magnet);
            viewModel.Catalog.SelectedLink = magnetLink;
            await viewModel.Catalog.UseSelectedLinkCommand.ExecuteAsync(CancellationToken.None);
            Assert.Equal(magnetLink.Uri.AbsoluteUri, Assert.Single(torrentService.OpenedMagnets));
        }
        finally
        {
            await viewModel.StopAsync();
        }
    }

    [Fact]
    public async Task CatalogViewModel_ReadsRepresentativeHtmlFromLoopbackHttp()
    {
        const string html = """
            <!doctype html>
            <html><body>
              <article class="release">
                <h2>Example release</h2>
                <a class="download-button" href="/files/release.zip" download>
                  Download <strong>archive</strong>
                </a>
                <a href="magnet:?xt=urn:btih:0123456789012345678901234567890123456789">
                  Magnet
                </a>
              </article>
            </body></html>
            """;
        await using var server = new LoopbackHttpServer(html, "text/html");
        using var httpClient = new HttpClient();
        var source = new HtmlCatalogSource(httpClient);
        var viewModel = new CatalogViewModel(
            [source],
            NullLogger<CatalogViewModel>.Instance,
            (_, _) => Task.CompletedTask)
        {
            SourceUrl = server.SourceUri.AbsoluteUri
        };

        await viewModel.LoadSourceCommand.ExecuteAsync(CancellationToken.None);

        Assert.Equal(2, viewModel.Entries.Count);
        var download = Assert.Single(viewModel.Entries, entry => entry.Title == "Download archive");
        Assert.Contains(download.Links, link => link.Kind == CatalogLinkKind.HttpDownload &&
                                                link.Uri == new Uri(server.SourceUri, "/files/release.zip"));
        var magnet = Assert.Single(viewModel.Entries, entry => entry.Title == "Magnet");
        Assert.Contains(magnet.Links, link => link.Kind == CatalogLinkKind.Magnet);
    }

    [Fact]
    public async Task CatalogViewModel_ReportsAndLogsChangedHtmlStructure()
    {
        await AssertUnreadableAndLoggedAsync(
            "<html><body><main><p>The catalog layout changed.</p></main></body></html>",
            "text/html",
            useHtmlSource: true);
    }

    [Fact]
    public async Task CatalogViewModel_ReportsAndLogsMalformedRss()
    {
        await AssertUnreadableAndLoggedAsync(
            "<rss><channel><item></channel></rss>",
            "application/rss+xml",
            useHtmlSource: false);
    }

    [Fact]
    public async Task CatalogViewModel_RejectsOversizedRssWithReadableLoggedError()
    {
        var oversizedFeed = $"<rss><channel><item><title>{new string('x', 2 * 1024 * 1024)}</title></item></channel></rss>";
        await AssertUnreadableAndLoggedAsync(
            oversizedFeed,
            "application/rss+xml",
            useHtmlSource: false,
            expectedStatusText: "taille maximale");
    }

    private static async Task AssertUnreadableAndLoggedAsync(
        string body,
        string contentType,
        bool useHtmlSource,
        string expectedStatusText = "Source illisible")
    {
        await using var server = new LoopbackHttpServer(body, contentType);
        using var httpClient = new HttpClient();
        ICatalogSource source = useHtmlSource
            ? new HtmlCatalogSource(httpClient)
            : new RssAtomCatalogSource(httpClient);
        var logger = new RecordingLogger<CatalogViewModel>();
        var viewModel = new CatalogViewModel([source], logger, (_, _) => Task.CompletedTask)
        {
            SourceUrl = server.SourceUri.AbsoluteUri
        };

        await viewModel.LoadSourceCommand.ExecuteAsync(CancellationToken.None);

        Assert.Empty(viewModel.Entries);
        Assert.Contains(expectedStatusText, viewModel.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(logger.Exceptions, exception => exception is not null);
    }

    private static MainViewModel CreateMainViewModel(
        IEnumerable<ICatalogSource> sources,
        ITorrentService torrentService,
        HttpClient httpClient,
        IMediaCatalog? mediaCatalog = null)
    {
        var settings = new UserSettings
        {
            DownloadDirectory = Path.Combine(Path.GetTempPath(), $"HyperFetch.Tests.{Guid.NewGuid():N}")
        };
        var catalog = mediaCatalog ?? new UnusedMediaCatalog();
        var mediaDownload = new MediaDownloadViewModel(
            catalog,
            new UnusedDownloadService(),
            new UnusedVideoStreamProvider(),
            new UnusedAudioStreamProvider(),
            new UnusedFfmpegRunner(),
            new PlaylistMp3Service(
                catalog,
                new UnusedPlaylistAudioDownloader(),
                new FfmpegMp3Converter("ffmpeg.exe", new UnusedFfmpegRunner())),
            NullLogger<MediaDownloadViewModel>.Instance);

        return new MainViewModel(
            new UnusedDownloadService(),
            new InMemoryHistoryStore(),
            torrentService,
            sources,
            mediaDownload,
            new LocalSharingViewModel(
                new LocalFileSharingService(NullLogger<LocalFileSharingService>.Instance, discoveryPort: 0),
                settings,
                NullLogger<LocalSharingViewModel>.Instance),
            httpClient,
            // Keep the worker idle so the test observes routing without starting downloads.
            new HttpDownloadOptions { MaxConcurrentDownloads = 0 },
            new UnusedLocalAiService(),
            settings,
            NullLogger<MainViewModel>.Instance,
            NullLoggerFactory.Instance);
    }

    private sealed class LoopbackHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _responseTask;

        public LoopbackHttpServer(string body, string contentType)
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            SourceUri = new Uri($"http://127.0.0.1:{port}/catalog");
            _responseTask = RespondOnceAsync(body, contentType);
        }

        public Uri SourceUri { get; }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            await _responseTask;
        }

        private async Task RespondOnceAsync(string body, string contentType)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            using var reader = new StreamReader(
                stream,
                Encoding.ASCII,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 1024,
                leaveOpen: true);
            while (await reader.ReadLineAsync() is { Length: > 0 })
            {
            }

            var bodyBytes = Encoding.UTF8.GetBytes(body);
            var header = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}; charset=utf-8\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header);
            await stream.WriteAsync(bodyBytes);
            await stream.FlushAsync();
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<Exception?> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Exceptions.Add(exception);
    }

    private sealed class RecordingTorrentService : ITorrentService
    {
        public List<string> OpenedMagnets { get; } = [];

        public IReadOnlyList<TorrentSnapshot> GetTorrents() => [];

        public void ConfigureNetworkOptions(TorrentNetworkOptions options)
        {
        }

        public Task RestoreAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<TorrentSnapshot> OpenTorrentAsync(
            string torrentPath,
            string destinationDirectory,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TorrentSnapshot> OpenMagnetAsync(
            string magnetUri,
            string destinationDirectory,
            CancellationToken cancellationToken = default)
        {
            OpenedMagnets.Add(magnetUri);
            return Task.FromResult(new TorrentSnapshot(
                Guid.NewGuid(), "Test torrent", "Downloading", 0, 0, 0, 0, 0, 0,
                destinationDirectory, [], [], 0, 0));
        }

        public Task PauseAsync(Guid torrentId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ResumeAsync(Guid torrentId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task StopAsync(Guid torrentId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task RemoveAsync(Guid torrentId, bool deleteData, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task HashCheckAsync(Guid torrentId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task SetFileSelectionAsync(
            Guid torrentId,
            IReadOnlyCollection<string> selectedFilePaths,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class UnusedDownloadService : IDownloadService
    {
        public Task<DownloadResult> DownloadAsync(
            DownloadRequest request,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<DownloadRequest>> GetResumableDownloadsAsync(
            string destinationDirectory,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DownloadRequest>>([]);

        public Task DiscardPartialDownloadAsync(
            DownloadRequest request,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class UnusedLocalAiService : ILocalAiService
    {
        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<string> CompleteAsync(
            string prompt,
            string? systemPrompt = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(string.Empty);
    }

    private sealed class InMemoryHistoryStore : IDownloadHistoryStore
    {
        public Task AddAsync(DownloadHistoryEntry entry, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<DownloadHistoryEntry>> SearchAsync(
            string? query = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DownloadHistoryEntry>>([]);
    }

    private sealed class UnusedMediaCatalog : IMediaCatalog
    {
        public Task<MediaItem> GetVideoAsync(MediaSource source, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
            MediaSource source,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
            MediaSource source,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

    }

    private sealed class AvailableMediaCatalog : IMediaCatalog
    {
        public Task<MediaItem> GetVideoAsync(
            MediaSource source,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new MediaItem(source.Id, "Test video", "Test artist", TimeSpan.FromMinutes(1), null));

        public Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
            MediaSource source,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MediaStreamOption>>(
            [
                new MediaStreamOption(
                    "audio",
                    MediaStreamKind.AudioOnly,
                    "m4a",
                    "mp4a.40.2",
                    128_000,
                    1_000_000,
                    "Audio",
                    null,
                    null)
            ]);

        public async IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
            MediaSource source,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new MediaItem("abcdefghijk", "First playlist video", "Test artist", TimeSpan.FromMinutes(1), null);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new MediaItem("lmnopqrstuv", "Second playlist video", "Test artist", TimeSpan.FromMinutes(2), null);
        }
    }

    private sealed class UnusedVideoStreamProvider : IYoutubeVideoStreamProvider
    {
        public Task<YoutubeStreamUris> GetStreamUrisAsync(
            string videoId,
            MediaStreamOption videoStream,
            MediaStreamOption audioStream,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedAudioStreamProvider : IYoutubeSelectedAudioStreamProvider
    {
        public Task<Uri> GetAudioStreamUriAsync(string videoId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Uri> GetAudioStreamUriAsync(
            string videoId,
            MediaStreamOption audioStream,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedFfmpegRunner : IFfmpegProcessRunner
    {
        public Task RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedPlaylistAudioDownloader : IPlaylistAudioDownloader
    {
        public Task DownloadAudioAsync(
            MediaItem video,
            string destinationPath,
            CancellationToken cancellationToken,
            IProgress<DownloadProgress>? progress = null) =>
            throw new NotSupportedException();
    }
}

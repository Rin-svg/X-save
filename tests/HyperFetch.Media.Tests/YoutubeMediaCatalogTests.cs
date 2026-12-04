using System.Runtime.CompilerServices;
using HyperFetch.Core.Media;
using HyperFetch.Media;

namespace HyperFetch.Media.Tests;

public sealed class YoutubeMediaCatalogTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk", "abcdefghijk")]
    [InlineData("https://youtu.be/abcdefghijk?t=10", "abcdefghijk")]
    [InlineData("https://m.youtube.com/shorts/abcdefghijk", "abcdefghijk")]
    public void Parse_ValidVideoUrl_ReturnsVideoSource(string url, string id)
    {
        var source = YoutubeSourceParser.Parse(url);

        Assert.Equal(MediaSourceKind.Video, source.Kind);
        Assert.Equal(id, source.Id);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PL1234567890")]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk&list=PL1234567890")]
    public void Parse_ValidPlaylistUrl_ReturnsPlaylistSource(string url)
    {
        var source = YoutubeSourceParser.Parse(url);

        Assert.Equal(MediaSourceKind.Playlist, source.Kind);
        Assert.Equal("PL1234567890", source.Id);
    }

    [Theory]
    [InlineData("http://www.youtube.com/watch?v=abcdefghijk")]
    [InlineData("https://youtube.com.attacker.test/watch?v=abcdefghijk")]
    [InlineData("https://www.youtube.com.evil/watch?v=abcdefghijk")]
    [InlineData("https://user@www.youtube.com/watch?v=abcdefghijk")]
    [InlineData("https://www.youtube.com:444/watch?v=abcdefghijk")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?v=abcdefghijk&v=aaaaaaaaaaa")]
    [InlineData("https://www.youtube.com/playlist?list=x")]
    [InlineData("https://www.youtube.com/channel/UC123")]
    [InlineData("https://www.youtube.com/other?list=PL1234567890")]
    public void Parse_InvalidOrUnsupportedUrl_ThrowsArgumentException(string url)
    {
        Assert.Throws<ArgumentException>(() => YoutubeSourceParser.Parse(url));
    }

    [Fact]
    public async Task GetVideoAsync_ValidatesAndDelegatesVideoId()
    {
        var expected = new MediaItem(
            "abcdefghijk",
            "Title",
            "Artist",
            TimeSpan.FromMinutes(3),
            new Uri("https://example.test/thumbnail.jpg"));
        var client = new FakeYoutubeMediaClient { Video = expected };
        var catalog = new YoutubeMediaCatalog(client);
        var source = YoutubeSourceParser.Parse("https://youtu.be/abcdefghijk");

        var result = await catalog.GetVideoAsync(source);

        Assert.Equal(expected, result);
        Assert.Equal(source.Id, client.RequestedVideoId);
    }

    [Fact]
    public async Task GetVideoStreamsAsync_ValidatesAndDelegatesVideoId()
    {
        var expected = new[]
        {
            new MediaStreamOption(
                "137",
                MediaStreamKind.VideoOnly,
                "mp4",
                "avc1",
                2_000_000,
                10_000_000,
                "1080p",
                1920,
                1080)
        };
        var client = new FakeYoutubeMediaClient { Streams = expected };
        var catalog = new YoutubeMediaCatalog(client);
        var source = YoutubeSourceParser.Parse("https://youtu.be/abcdefghijk");

        var streams = await catalog.GetVideoStreamsAsync(source);

        Assert.Equal(expected, streams);
        Assert.Equal(source.Id, client.RequestedStreamsVideoId);
    }

    [Fact]
    public async Task GetVideoStreamsAsync_RejectsPlaylistSource()
    {
        var catalog = new YoutubeMediaCatalog(new FakeYoutubeMediaClient());

        await Assert.ThrowsAsync<ArgumentException>(() => catalog.GetVideoStreamsAsync(
            new MediaSource("PL1234567890", MediaSourceKind.Playlist)));
    }

    [Fact]
    public async Task GetVideoAsync_RejectsPlaylistSource()
    {
        var catalog = new YoutubeMediaCatalog(new FakeYoutubeMediaClient());

        await Assert.ThrowsAsync<ArgumentException>(() => catalog.GetVideoAsync(
            new MediaSource("PL1234567890", MediaSourceKind.Playlist)));
    }

    [Fact]
    public async Task GetVideoAsync_RejectsInvalidSourceIdentifier()
    {
        var catalog = new YoutubeMediaCatalog(new FakeYoutubeMediaClient());

        await Assert.ThrowsAsync<ArgumentException>(() => catalog.GetVideoAsync(
            new MediaSource("invalid", MediaSourceKind.Video)));
    }

    [Fact]
    public async Task GetPlaylistVideosAsync_DelegatesAndYieldsItems()
    {
        var expected = new[]
        {
            new MediaItem("abcdefghijk", "Title", "Artist", TimeSpan.FromMinutes(3), null)
        };
        var client = new FakeYoutubeMediaClient { PlaylistVideos = expected };
        var catalog = new YoutubeMediaCatalog(client);
        var source = YoutubeSourceParser.Parse("https://www.youtube.com/playlist?list=PL1234567890");
        var actual = new List<MediaItem>();

        await foreach (var video in catalog.GetPlaylistVideosAsync(source))
        {
            actual.Add(video);
        }

        Assert.Equal(expected, actual);
        Assert.Equal(source.Id, client.RequestedPlaylistId);
    }

    [Fact]
    public async Task GetPlaylistVideosAsync_PropagatesCancellation()
    {
        using var cancellationSource = new CancellationTokenSource();
        await cancellationSource.CancelAsync();
        var catalog = new YoutubeMediaCatalog(new FakeYoutubeMediaClient());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in catalog.GetPlaylistVideosAsync(
                new MediaSource("PL1234567890", MediaSourceKind.Playlist),
                cancellationSource.Token))
            {
            }
        });
    }

    private sealed class FakeYoutubeMediaClient : IYoutubeMediaClient
    {
        public MediaItem? Video { get; init; }

        public IReadOnlyList<MediaItem> PlaylistVideos { get; init; } = [];

        public IReadOnlyList<MediaStreamOption> Streams { get; init; } = [];

        public string? RequestedVideoId { get; private set; }

        public string? RequestedStreamsVideoId { get; private set; }

        public string? RequestedPlaylistId { get; private set; }

        public Task<MediaItem> GetVideoAsync(string videoId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedVideoId = videoId;
            return Task.FromResult(Video ?? throw new InvalidOperationException("No fake video configured."));
        }

        public Task<IReadOnlyList<MediaStreamOption>> GetVideoStreamsAsync(
            string videoId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedStreamsVideoId = videoId;
            return Task.FromResult(Streams);
        }

        public async IAsyncEnumerable<MediaItem> GetPlaylistVideosAsync(
            string playlistId,
            [EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedPlaylistId = playlistId;
            foreach (var video in PlaylistVideos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return video;
            }

            await Task.Yield();
        }
    }
}

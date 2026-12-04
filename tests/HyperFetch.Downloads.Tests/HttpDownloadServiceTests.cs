using System.Net;
using System.Net.Http.Headers;
using HyperFetch.Core.Downloads;

namespace HyperFetch.Downloads.Tests;

public sealed class HttpDownloadServiceTests
{
    [Fact]
    public async Task DownloadAsync_UsesRangesAndWritesSegmentsAtTheirOffsets()
    {
        var data = Enumerable.Range(0, 3 * 1024 * 1024 + 17)
            .Select(index => (byte)(index % 251))
            .ToArray();
        using var directory = new TemporaryDirectory();
        using var client = CreateClient(new MemoryDownloadHandler(
            data,
            advertisesRanges: true,
            honorsRangeRequests: true));
        var service = new HttpDownloadService(client, new HttpDownloadOptions
        {
            MaxConnections = 4,
            SegmentSizeBytes = 1024 * 1024,
            MinimumSegmentedSizeBytes = 1024 * 1024,
            BufferSizeBytes = 4096
        });

        var result = await service.DownloadAsync(new DownloadRequest(
            new Uri("https://example.test/archive.bin"),
            directory.Path));

        Assert.Equal(data.Length, result.BytesDownloaded);
        Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
        Assert.Equal("archive.bin", System.IO.Path.GetFileName(result.FilePath));
    }

    [Fact]
    public async Task DownloadAsync_FallsBackWhenServerIgnoresRangeRequests()
    {
        var data = Enumerable.Range(0, 2048).Select(index => (byte)index).ToArray();
        using var directory = new TemporaryDirectory();
        using var client = CreateClient(new MemoryDownloadHandler(
            data,
            advertisesRanges: true,
            honorsRangeRequests: false));
        var service = new HttpDownloadService(client, new HttpDownloadOptions
        {
            SegmentSizeBytes = 512,
            MinimumSegmentedSizeBytes = 1,
            BufferSizeBytes = 256
        });

        var result = await service.DownloadAsync(new DownloadRequest(
            new Uri("https://example.test/archive.bin"),
            directory.Path));

        Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
    }

    [Fact]
    public async Task DownloadAsync_SanitizesFileNameAndNeverOverwritesAnExistingFile()
    {
        var data = new byte[] { 1, 2, 3 };
        using var directory = new TemporaryDirectory();
        using var client = CreateClient(new MemoryDownloadHandler(data, advertisesRanges: false));
        var service = new HttpDownloadService(client);
        var request = new DownloadRequest(
            new Uri("https://example.test/file.bin"),
            directory.Path,
            @"..\outside.bin");

        var first = await service.DownloadAsync(request);
        var second = await service.DownloadAsync(request);

        Assert.StartsWith(directory.Path, first.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(directory.Path, second.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(first.FilePath, second.FilePath);
        Assert.Equal(data, await File.ReadAllBytesAsync(first.FilePath));
        Assert.Equal(data, await File.ReadAllBytesAsync(second.FilePath));
    }

    [Fact]
    public async Task DownloadAsync_RemovesTemporaryFileWhenTheRequestFails()
    {
        using var directory = new TemporaryDirectory();
        using var client = CreateClient(new FailingDownloadHandler());
        var service = new HttpDownloadService(client);

        await Assert.ThrowsAsync<HttpRequestException>(() => service.DownloadAsync(new DownloadRequest(
            new Uri("https://example.test/missing.bin"),
            directory.Path)));

        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    [Fact]
    public async Task DownloadAsync_ResumesCompletedSegmentsWithoutRequestingThemAgain()
    {
        var data = Enumerable.Range(0, 2048).Select(index => (byte)(index % 251)).ToArray();
        using var directory = new TemporaryDirectory();
        using var handler = new InterruptAfterFirstRangeHandler(data);
        using var client = CreateClient(handler);
        var service = new HttpDownloadService(client, new HttpDownloadOptions
        {
            MaxConnections = 1,
            SegmentSizeBytes = 512,
            MinimumSegmentedSizeBytes = 1,
            BufferSizeBytes = 128
        });
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress<DownloadProgress>(report =>
        {
            if (report.BytesReceived >= 512)
            {
                cancellation.Cancel();
            }
        });
        var request = new DownloadRequest(new Uri("https://example.test/resume.bin"), directory.Path);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DownloadAsync(request, progress, cancellation.Token));

        var resumable = await service.GetResumableDownloadsAsync(directory.Path);
        Assert.Single(resumable);

        using var secondClient = CreateClient(handler);
        var resumedService = new HttpDownloadService(secondClient, new HttpDownloadOptions
        {
            MaxConnections = 1,
            SegmentSizeBytes = 512,
            MinimumSegmentedSizeBytes = 1,
            BufferSizeBytes = 128
        });
        var result = await resumedService.DownloadAsync(request);

        Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
        Assert.Equal(1, handler.GetRangeRequestCount(0));
        Assert.Equal(1, handler.GetRangeRequestCount(1));
        Assert.Equal(1, handler.GetRangeRequestCount(2));
        Assert.Equal(1, handler.GetRangeRequestCount(3));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.part"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.json"));
    }

    private static HttpClient CreateClient(HttpMessageHandler handler) => new(handler);

    private sealed class MemoryDownloadHandler(
        byte[] data,
        bool advertisesRanges,
        bool honorsRangeRequests = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = data.Length;
                if (advertisesRanges)
                {
                    head.Headers.AcceptRanges.Add("bytes");
                }

                return Task.FromResult(head);
            }

            if (request.Headers.Range is { Ranges: var ranges } &&
                ranges.Count > 0 &&
                honorsRangeRequests)
            {
                var range = ranges.Single();
                var start = checked((int)range.From!.Value);
                var end = checked((int)range.To!.Value);
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(data[start..(end + 1)])
                };
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);
                return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(data)
            });
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"HyperFetch.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            Directory.Delete(Path, recursive: true);
        }
    }

    private sealed class FailingDownloadHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var statusCode = request.Method == HttpMethod.Head
                ? HttpStatusCode.MethodNotAllowed
                : HttpStatusCode.NotFound;

            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }

    private sealed class InterruptAfterFirstRangeHandler(byte[] data) : HttpMessageHandler
    {
        private readonly Dictionary<int, int> _rangeRequests = [];

        public int GetRangeRequestCount(int segmentIndex) =>
            _rangeRequests.GetValueOrDefault(segmentIndex);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = data.Length;
                head.Headers.AcceptRanges.Add("bytes");
                head.Headers.ETag = new EntityTagHeaderValue("\"test-version\"");
                return Task.FromResult(head);
            }

            var range = request.Headers.Range!.Ranges.Single();
            var start = checked((int)range.From!.Value);
            var end = checked((int)range.To!.Value);
            var segmentIndex = start / 512;
            _rangeRequests[segmentIndex] = _rangeRequests.GetValueOrDefault(segmentIndex) + 1;
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(data[start..(end + 1)])
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);
            response.Headers.ETag = new EntityTagHeaderValue("\"test-version\"");
            return Task.FromResult(response);
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

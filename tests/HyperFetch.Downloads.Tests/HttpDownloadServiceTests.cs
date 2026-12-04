using System.Collections.Concurrent;
using System.Diagnostics;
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
        Assert.True(result.UsedSingleConnectionFallback);
    }

    [Fact]
    public async Task DownloadAsync_UsesSingleConnectionAndReportsWhenServerDoesNotSupportRanges()
    {
        var data = Enumerable.Range(0, 2048).Select(index => (byte)(index % 251)).ToArray();
        using var directory = new TemporaryDirectory();
        using var client = CreateClient(new MemoryDownloadHandler(
            data,
            advertisesRanges: false));
        var service = new HttpDownloadService(client, new HttpDownloadOptions
        {
            MaxConnections = 4,
            SegmentSizeBytes = 512,
            MinimumSegmentedSizeBytes = 512,
            BufferSizeBytes = 256
        });
        var progress = new List<DownloadProgress>();

        var result = await service.DownloadAsync(
            new DownloadRequest(new Uri("https://example.test/no-ranges.bin"), directory.Path),
            new InlineProgress<DownloadProgress>(progress.Add));

        Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
        Assert.True(result.UsedSingleConnectionFallback);
        Assert.NotEmpty(progress);
        Assert.All(progress, item => Assert.True(item.UsedSingleConnectionFallback));
        Assert.All(progress, item => Assert.Equal(1, item.ActiveConnections));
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

    [Fact]
    public async Task DownloadAsync_AfterNetworkInterruptionResumesCompletedSegmentsInNewService()
    {
        var data = Enumerable.Range(0, 2048).Select(index => (byte)(index % 251)).ToArray();
        using var directory = new TemporaryDirectory();
        using var handler = new FailOnceAfterFirstSegmentHandler(data);
        var options = new HttpDownloadOptions
        {
            MaxConnections = 1,
            SegmentSizeBytes = 512,
            MinimumSegmentedSizeBytes = 512,
            BufferSizeBytes = 128
        };
        var request = new DownloadRequest(
            new Uri("https://example.test/network-resume.bin"),
            directory.Path);
        using (var firstClient = CreateClient(handler))
        {
            var firstService = new HttpDownloadService(firstClient, options);
            await Assert.ThrowsAsync<HttpRequestException>(() =>
                firstService.DownloadAsync(request));
        }

        using var resumeProbeClient = CreateClient(handler);
        var resumable = await new HttpDownloadService(resumeProbeClient, options)
            .GetResumableDownloadsAsync(directory.Path);
        Assert.Single(resumable);

        using var restartedClient = CreateClient(handler);
        var restartedService = new HttpDownloadService(restartedClient, options);
        var result = await restartedService.DownloadAsync(request);

        Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
        Assert.Equal(1, handler.GetRangeRequestCount(0));
        Assert.Equal(2, handler.GetRangeRequestCount(1));
        Assert.Equal(1, handler.GetRangeRequestCount(2));
        Assert.Equal(1, handler.GetRangeRequestCount(3));
    }

    [Fact]
    public async Task DiscardPartialDownloadAsync_RemovesPartialDataAndResumeStateForOnlyThatSource()
    {
        var data = Enumerable.Range(0, 2048).Select(index => (byte)(index % 251)).ToArray();
        using var directory = new TemporaryDirectory();
        using var handler = new FailOnceAfterFirstSegmentHandler(data);
        using var client = CreateClient(handler);
        var service = new HttpDownloadService(client, new HttpDownloadOptions
        {
            MaxConnections = 1,
            SegmentSizeBytes = 512,
            MinimumSegmentedSizeBytes = 512,
            BufferSizeBytes = 128
        });
        var request = new DownloadRequest(
            new Uri("https://example.test/discard.bin"),
            directory.Path);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.DownloadAsync(request));
        var unrelatedPartial = System.IO.Path.Combine(directory.Path, ".unrelated.FFFFFFFFFFFFFFFF.part");
        var unrelatedState = unrelatedPartial + ".json";
        var unrelatedRequest = new DownloadRequest(
            new Uri("https://example.test/unrelated.bin"),
            directory.Path);
        await File.WriteAllBytesAsync(unrelatedPartial, [42]);
        await File.WriteAllTextAsync(unrelatedState, """
            {"Source":"https://example.test/unrelated.bin","TotalBytes":1,"SegmentSizeBytes":1,"Validator":"\"stable\"","FileName":"unrelated.bin","CompletedSegments":[]}
            """);

        await service.DiscardPartialDownloadAsync(request);

        var resumable = await service.GetResumableDownloadsAsync(directory.Path);
        Assert.Equal(unrelatedRequest.Source, Assert.Single(resumable).Source);
        var sourceKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(request.Source.AbsoluteUri)))[..16];
        Assert.Empty(Directory.EnumerateFiles(directory.Path, $"*.{sourceKey}.part*"));
        Assert.True(File.Exists(unrelatedPartial));
        Assert.True(File.Exists(unrelatedState));
    }

    [Fact]
    public async Task DownloadAsync_AfterAbruptProcessTerminationResumesWithoutRedownloadingSavedSegments()
    {
        using var directory = new TemporaryDirectory();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.StartInfo.ArgumentList.Add(GetCrashHarnessPath());
        process.StartInfo.ArgumentList.Add(directory.Path);

        Assert.True(process.Start());
        try
        {
            var ready = await process.StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal("READY_TO_TERMINATE", ready);
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

            var priorRequests = await File.ReadAllLinesAsync(
                System.IO.Path.Combine(directory.Path, "crash-test-requests.log"));
            Assert.Equal(["0", "1"], priorRequests);

            var data = Enumerable.Range(0, 2048).Select(index => (byte)(index % 251)).ToArray();
            var options = new HttpDownloadOptions
            {
                MaxConnections = 1,
                SegmentSizeBytes = 512,
                MinimumSegmentedSizeBytes = 512,
                BufferSizeBytes = 128
            };
            var restartedHandler = new RecordingRangeDownloadHandler(data);
            using var restartClient = CreateClient(restartedHandler);
            var service = new HttpDownloadService(restartClient, options);
            Assert.Single(await service.GetResumableDownloadsAsync(directory.Path));

            var result = await service.DownloadAsync(new DownloadRequest(
                new Uri("https://crash-test.invalid/archive.bin"),
                directory.Path));

            Assert.Equal(data, await File.ReadAllBytesAsync(result.FilePath));
            Assert.Equal(0, restartedHandler.GetRangeRequestCount(0));
            Assert.Equal(1, restartedHandler.GetRangeRequestCount(1));
            Assert.Equal(1, restartedHandler.GetRangeRequestCount(2));
            Assert.Equal(1, restartedHandler.GetRangeRequestCount(3));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    private static string GetCrashHarnessPath()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name
            ?? throw new DirectoryNotFoundException("The test build configuration directory was not found.");
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var path = System.IO.Path.Combine(
                directory.FullName,
                "tests",
                "HyperFetch.CrashHarness",
                "bin",
                configuration,
                "net10.0",
                "HyperFetch.CrashHarness.dll");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("The crash-recovery test harness was not built.");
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
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Delete(Path, recursive: true);
                    return;
                }
                catch (IOException) when (attempt < 9)
                {
                    Thread.Sleep(TimeSpan.FromMilliseconds(100));
                }
            }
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

    private sealed class FailOnceAfterFirstSegmentHandler(byte[] data) : HttpMessageHandler
    {
        private readonly Dictionary<int, int> _rangeRequests = [];
        private bool _hasInterrupted;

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
                head.Headers.ETag = new EntityTagHeaderValue("\"stable-version\"");
                return Task.FromResult(head);
            }

            var range = request.Headers.Range!.Ranges.Single();
            var start = checked((int)range.From!.Value);
            var end = checked((int)range.To!.Value);
            var segmentIndex = start / 512;
            _rangeRequests[segmentIndex] = _rangeRequests.GetValueOrDefault(segmentIndex) + 1;
            if (segmentIndex == 1 && !_hasInterrupted)
            {
                _hasInterrupted = true;
                throw new HttpRequestException("Simulated network interruption.");
            }

            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(data[start..(end + 1)])
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);
            response.Headers.ETag = new EntityTagHeaderValue("\"stable-version\"");
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingRangeDownloadHandler(byte[] data) : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<int, int> _rangeRequests = new();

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
                head.Headers.ETag = new EntityTagHeaderValue("\"crash-test-version\"");
                return Task.FromResult(head);
            }

            var range = request.Headers.Range!.Ranges.Single();
            var start = checked((int)range.From!.Value);
            var end = checked((int)range.To!.Value);
            var segmentIndex = start / 512;
            _rangeRequests.AddOrUpdate(segmentIndex, 1, static (_, count) => count + 1);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(data[start..(end + 1)])
            };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, data.Length);
            response.Headers.ETag = new EntityTagHeaderValue("\"crash-test-version\"");
            return Task.FromResult(response);
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

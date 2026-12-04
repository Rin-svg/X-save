using System.Net;
using System.Net.Http.Headers;
using HyperFetch.Core.Downloads;
using HyperFetch.Downloads;

if (args.Length != 1)
{
    throw new ArgumentException("Expected a destination directory.");
}

var destination = Path.GetFullPath(args[0]);
Directory.CreateDirectory(destination);
var source = new Uri("https://crash-test.invalid/archive.bin");
var request = new DownloadRequest(source, destination);
using var handler = new StopAfterFirstSegmentHandler(destination);
using var client = new HttpClient(handler);
var service = new HttpDownloadService(client, new HttpDownloadOptions
{
    MaxConnections = 1,
    SegmentSizeBytes = 512,
    MinimumSegmentedSizeBytes = 512,
    BufferSizeBytes = 128
});

await service.DownloadAsync(request);
throw new InvalidOperationException("The crash harness unexpectedly completed.");

internal sealed class StopAfterFirstSegmentHandler(string destination) : HttpMessageHandler
{
    private static readonly byte[] Data = Enumerable.Range(0, 2048)
        .Select(index => (byte)(index % 251))
        .ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Head)
        {
            var head = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([])
            };
            head.Content.Headers.ContentLength = Data.Length;
            head.Headers.AcceptRanges.Add("bytes");
            head.Headers.ETag = new EntityTagHeaderValue("\"crash-test-version\"");
            return head;
        }

        var range = request.Headers.Range!.Ranges.Single();
        var start = checked((int)range.From!.Value);
        var end = checked((int)range.To!.Value);
        var segmentIndex = start / 512;
        await File.AppendAllTextAsync(
            Path.Combine(destination, "crash-test-requests.log"),
            $"{segmentIndex}{Environment.NewLine}",
            cancellationToken);

        if (segmentIndex > 0)
        {
            await Console.Out.WriteLineAsync("READY_TO_TERMINATE");
            await Console.Out.FlushAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(Data[start..(end + 1)])
        };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, Data.Length);
        response.Headers.ETag = new EntityTagHeaderValue("\"crash-test-version\"");
        return response;
    }
}

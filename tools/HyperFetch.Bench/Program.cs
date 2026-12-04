using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using HyperFetch.Core.Downloads;
using HyperFetch.Downloads;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var options = BenchmarkOptions.Parse(args);
if (options.ShowHelp)
{
    Console.WriteLine("""
        HyperFetch local download benchmark

        Usage:
          dotnet run --project tools/HyperFetch.Bench -c Release -- [options]

        Options:
          --size-mib <n>                    Download size (default: 32)
          --limit-mib-per-connection <n>    Simulated per-connection cap (default: 4)
          --connections <n,n,...>           Parallel connection counts (default: 1,4,8,16)
          --rounds <n>                      Runs per connection count (default: 3)
          --help                            Show this help
        """);
    return;
}

var sizeBytes = checked((long)options.SizeMiB * 1024 * 1024);
var expectedHash = await ComputeExpectedHashAsync(sizeBytes);
var app = BuildServer(sizeBytes, options.LimitMiBPerConnection);
await app.StartAsync();

try
{
    var addresses = app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()?.Addresses;
    var address = addresses?.SingleOrDefault()
        ?? throw new InvalidOperationException("The local benchmark server did not publish its address.");
    var source = new Uri(new Uri(address), "payload.bin");
    var outputDirectory = Path.Combine(Path.GetTempPath(), $"HyperFetch.Bench.{Guid.NewGuid():N}");
    Directory.CreateDirectory(outputDirectory);

    try
    {
        Console.WriteLine($"Payload: {options.SizeMiB} MiB; per-connection cap: {options.LimitMiBPerConnection} MiB/s");
        Console.WriteLine($"Rounds: {options.Rounds}; connections: {string.Join(", ", options.Connections)}");
        Console.WriteLine();
        Console.WriteLine("Connections | Median seconds | Median MiB/s | SHA-256");
        Console.WriteLine("------------|----------------|--------------|--------");

        foreach (var connectionCount in options.Connections)
        {
            var durations = new List<double>();
            string? actualHash = null;

            for (var round = 0; round < options.Rounds; round++)
            {
                var handler = new SocketsHttpHandler
                {
                    MaxConnectionsPerServer = connectionCount,
                    AutomaticDecompression = DecompressionMethods.None
                };
                using var client = new HttpClient(handler)
                {
                    Timeout = Timeout.InfiniteTimeSpan
                };
                var service = new HttpDownloadService(client, new HttpDownloadOptions
                {
                    MaxConnections = connectionCount,
                    SegmentSizeBytes = 1024 * 1024,
                    MinimumSegmentedSizeBytes = 1024 * 1024,
                    BufferSizeBytes = 128 * 1024
                });

                var timer = Stopwatch.StartNew();
                var result = await service.DownloadAsync(new DownloadRequest(source, outputDirectory));
                timer.Stop();
                durations.Add(timer.Elapsed.TotalSeconds);

                await using (var file = File.OpenRead(result.FilePath))
                {
                    actualHash = Convert.ToHexString(await SHA256.HashDataAsync(file));
                }

                if (!StringComparer.Ordinal.Equals(expectedHash, actualHash))
                {
                    throw new InvalidDataException(
                        $"Integrity check failed for {connectionCount} connections, round {round + 1}.");
                }

                File.Delete(result.FilePath);
            }

            durations.Sort();
            var middle = durations.Count / 2;
            var medianSeconds = durations.Count % 2 == 0
                ? (durations[middle - 1] + durations[middle]) / 2
                : durations[middle];
            var throughput = options.SizeMiB / medianSeconds;
            Console.WriteLine(
                $"{connectionCount,11} | {medianSeconds,14:F2} | {throughput,12:F2} | {actualHash}");
        }
    }
    finally
    {
        Directory.Delete(outputDirectory, recursive: true);
    }
}
finally
{
    await app.StopAsync();
    await app.DisposeAsync();
}

static WebApplication BuildServer(long sizeBytes, int limitMiBPerConnection)
{
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
    var app = builder.Build();
    var bytesPerSecond = checked((long)limitMiBPerConnection * 1024 * 1024);

    app.MapMethods("/payload.bin", ["GET", "HEAD"], async context =>
    {
        context.Response.Headers["Accept-Ranges"] = "bytes";
        context.Response.Headers.ETag = "\"benchmark-v1\"";
        context.Response.ContentType = "application/octet-stream";

        if (HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.ContentLength = sizeBytes;
            return;
        }

        long start = 0;
        long end = sizeBytes - 1;
        if (RangeHeaderValue.TryParse(context.Request.Headers["Range"].ToString(), out var range) &&
            range?.Ranges.Count == 1 &&
            range.Ranges.First().From is { } rangeStart &&
            range.Ranges.First().To is { } rangeEnd)
        {
            start = rangeStart;
            end = Math.Min(rangeEnd, sizeBytes - 1);
            context.Response.StatusCode = StatusCodes.Status206PartialContent;
            context.Response.Headers.ContentRange =
                new ContentRangeHeaderValue(start, end, sizeBytes).ToString();
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
        }

        context.Response.ContentLength = end - start + 1;
        var buffer = new byte[64 * 1024];
        long position = start;
        var remaining = end - start + 1;
        var stopwatch = Stopwatch.StartNew();

        while (remaining > 0)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            var bytesToWrite = (int)Math.Min(buffer.Length, remaining);
            FillPayload(buffer.AsSpan(0, bytesToWrite), position);
            await context.Response.Body.WriteAsync(buffer.AsMemory(0, bytesToWrite), context.RequestAborted);

            position += bytesToWrite;
            remaining -= bytesToWrite;
            var expectedElapsed = TimeSpan.FromSeconds((position - start) / (double)bytesPerSecond);
            var delay = expectedElapsed - stopwatch.Elapsed;
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, context.RequestAborted);
            }
        }
    });

    return app;
}

static async Task<string> ComputeExpectedHashAsync(long sizeBytes)
{
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var buffer = new byte[64 * 1024];
    long position = 0;

    while (position < sizeBytes)
    {
        var count = (int)Math.Min(buffer.Length, sizeBytes - position);
        FillPayload(buffer.AsSpan(0, count), position);
        hash.AppendData(buffer.AsSpan(0, count));
        position += count;
    }

    await Task.CompletedTask;
    return Convert.ToHexString(hash.GetHashAndReset());
}

static void FillPayload(Span<byte> buffer, long offset)
{
    for (var index = 0; index < buffer.Length; index++)
    {
        buffer[index] = (byte)((offset + index) % 251);
    }
}

internal sealed record BenchmarkOptions(
    int SizeMiB,
    int LimitMiBPerConnection,
    int[] Connections,
    int Rounds,
    bool ShowHelp)
{
    public static BenchmarkOptions Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var showHelp = false;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == "--help")
            {
                showHelp = true;
                continue;
            }

            if (!args[index].StartsWith("--", StringComparison.Ordinal) || index + 1 >= args.Length)
            {
                throw new ArgumentException($"Option invalide : {args[index]}");
            }

            values[args[index]] = args[++index];
        }

        var sizeMiB = ParsePositiveInt(values, "--size-mib", 32);
        var limit = ParsePositiveInt(values, "--limit-mib-per-connection", 4);
        var rounds = ParsePositiveInt(values, "--rounds", 3);
        var connections = values.TryGetValue("--connections", out var rawConnections)
            ? rawConnections.Split(',').Select(value => ParsePositiveInt(value, "--connections")).Distinct().ToArray()
            : [1, 4, 8, 16];

        if (connections.Length == 0)
        {
            throw new ArgumentException("Indiquez au moins une valeur pour --connections.");
        }

        return new BenchmarkOptions(sizeMiB, limit, connections, rounds, showHelp);
    }

    private static int ParsePositiveInt(
        IReadOnlyDictionary<string, string> values,
        string option,
        int defaultValue) =>
        values.TryGetValue(option, out var value)
            ? ParsePositiveInt(value, option)
            : defaultValue;

    private static int ParsePositiveInt(string value, string option)
    {
        if (!int.TryParse(value, out var parsed) || parsed < 1)
        {
            throw new ArgumentException($"{option} doit être un entier strictement positif.");
        }

        return parsed;
    }
}

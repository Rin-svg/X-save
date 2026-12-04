using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using HyperFetch.Core.Downloads;

namespace HyperFetch.Downloads;

public sealed class HttpDownloadService : IDownloadService
{
    private readonly HttpClient _httpClient;
    private readonly HttpDownloadOptions _options;

    public HttpDownloadService(HttpClient httpClient, HttpDownloadOptions? options = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? new HttpDownloadOptions();
        _options.Validate();
    }

    public async Task<DownloadResult> DownloadAsync(
        DownloadRequest request,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        Directory.CreateDirectory(request.DestinationDirectory);

        var metadata = await ProbeAsync(request.Source, cancellationToken).ConfigureAwait(false);
        var fileName = SanitizeFileName(request.FileName ?? metadata.FileName ?? GetFileName(request.Source));
        var temporaryPath = Path.Combine(
            request.DestinationDirectory,
            $".{fileName}.{Guid.NewGuid():N}.part");

        try
        {
            if (metadata.SupportsRanges &&
                metadata.ContentLength >= _options.MinimumSegmentedSizeBytes)
            {
                try
                {
                    await DownloadSegmentedAsync(
                        request.Source,
                        temporaryPath,
                        metadata.ContentLength!.Value,
                        CreateIfRangeValidator(metadata),
                        progress,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (RangeNotSupportedException)
                {
                    File.Delete(temporaryPath);
                    var downloadedBytes = await DownloadSingleAsync(
                        request.Source,
                        temporaryPath,
                        progress,
                        cancellationToken).ConfigureAwait(false);
                    return MoveToFinalPath(temporaryPath, request.DestinationDirectory, fileName, downloadedBytes);
                }

                return MoveToFinalPath(
                    temporaryPath,
                    request.DestinationDirectory,
                    fileName,
                    metadata.ContentLength!.Value);
            }

            var bytesDownloaded = await DownloadSingleAsync(
                request.Source,
                temporaryPath,
                progress,
                cancellationToken).ConfigureAwait(false);
            return MoveToFinalPath(temporaryPath, request.DestinationDirectory, fileName, bytesDownloaded);
        }
        catch
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }

            throw;
        }
    }

    private async Task<DownloadMetadata> ProbeAsync(Uri source, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, source);
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            return DownloadMetadata.Empty;
        }

        response.EnsureSuccessStatusCode();

        var supportsRanges = response.Headers.AcceptRanges.Contains("bytes");
        var contentLength = response.Content.Headers.ContentLength;
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName;

        return new DownloadMetadata(
            supportsRanges,
            contentLength,
            fileName?.Trim('"'),
            response.Headers.ETag,
            response.Content.Headers.LastModified);
    }

    private static RangeConditionHeaderValue? CreateIfRangeValidator(DownloadMetadata metadata)
    {
        if (metadata.EntityTag is { IsWeak: false } entityTag)
        {
            return new RangeConditionHeaderValue(entityTag);
        }

        return metadata.LastModified is { } lastModified
            ? new RangeConditionHeaderValue(lastModified)
            : null;
    }

    private async Task DownloadSegmentedAsync(
        Uri source,
        string temporaryPath,
        long contentLength,
        RangeConditionHeaderValue? ifRange,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var segments = new ConcurrentQueue<DownloadSegment>(
            CreateSegments(contentLength, _options.SegmentSizeBytes));
        var transferred = 0L;

        await using var output = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            _options.BufferSizeBytes,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        output.SetLength(contentLength);

        var workerCount = Math.Min(_options.MaxConnections, segments.Count);
        var workers = Enumerable.Range(0, workerCount)
            .Select(_ => DownloadSegmentsAsync(
                source,
                output.SafeFileHandle,
                contentLength,
                segments,
                ifRange,
                bytes => Interlocked.Add(ref transferred, bytes),
                progress,
                workerCount,
                cancellationToken));

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private async Task DownloadSegmentsAsync(
        Uri source,
        Microsoft.Win32.SafeHandles.SafeFileHandle outputHandle,
        long totalBytes,
        ConcurrentQueue<DownloadSegment> segments,
        RangeConditionHeaderValue? ifRange,
        Func<long, long> addTransferred,
        IProgress<DownloadProgress>? progress,
        int workerCount,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[_options.BufferSizeBytes];

        while (segments.TryDequeue(out var segment))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            request.Headers.Range = new RangeHeaderValue(segment.Start, segment.End);
            request.Headers.IfRange = ifRange;

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new RangeNotSupportedException();
            }

            var contentRange = response.Content.Headers.ContentRange;
            if (contentRange?.From != segment.Start ||
                contentRange.To != segment.End ||
                contentRange.Length != totalBytes)
            {
                throw new RangeNotSupportedException();
            }

            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            var position = segment.Start;
            var remainingBytes = segment.Length;
            while (remainingBytes > 0)
            {
                var bytesRead = await input.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, remainingBytes)),
                    cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    throw new InvalidDataException("Le serveur a interrompu un segment avant son terme.");
                }

                await RandomAccess.WriteAsync(
                    outputHandle,
                    buffer.AsMemory(0, bytesRead),
                    position,
                    cancellationToken).ConfigureAwait(false);

                position += bytesRead;
                remainingBytes -= bytesRead;
                var bytesReceived = addTransferred(bytesRead);
                progress?.Report(new DownloadProgress(
                    bytesReceived,
                    totalBytes,
                    workerCount,
                    IsSegmented: true));
            }

            if (await input.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new InvalidDataException("Le serveur a envoyé plus de données que la plage demandée.");
            }
        }
    }

    private async Task<long> DownloadSingleAsync(
        Uri source,
        string temporaryPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        using var response = await _httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        await using var output = new FileStream(
            temporaryPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            _options.BufferSizeBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var buffer = new byte[_options.BufferSizeBytes];
        long bytesReceived = 0;
        while (true)
        {
            var bytesRead = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
            bytesReceived += bytesRead;
            progress?.Report(new DownloadProgress(
                bytesReceived,
                totalBytes,
                ActiveConnections: 1,
                IsSegmented: false));
        }

        if (totalBytes is not null && bytesReceived != totalBytes)
        {
            throw new InvalidDataException("Le téléchargement ne correspond pas à la taille annoncée par le serveur.");
        }

        return bytesReceived;
    }

    private static IEnumerable<DownloadSegment> CreateSegments(long contentLength, int segmentSizeBytes)
    {
        for (long start = 0; start < contentLength; start += segmentSizeBytes)
        {
            yield return new DownloadSegment(start, Math.Min(start + segmentSizeBytes - 1, contentLength - 1));
        }
    }

    private static string GetFileName(Uri source)
    {
        var escapedPath = source.GetComponents(UriComponents.Path, UriFormat.Unescaped);
        var lastSegment = escapedPath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return string.IsNullOrWhiteSpace(lastSegment) ? "download" : lastSegment;
    }

    private static string SanitizeFileName(string fileName)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var sanitized = new string(fileName
            .Select(character => invalidCharacters.Contains(character) || char.IsControl(character) ? '_' : character)
            .ToArray())
            .Trim()
            .TrimEnd('.', ' ');

        if (string.IsNullOrWhiteSpace(sanitized) || sanitized is "." or "..")
        {
            sanitized = "download";
        }

        var baseName = Path.GetFileNameWithoutExtension(sanitized);
        if (IsReservedWindowsName(baseName))
        {
            sanitized = $"_{sanitized}";
        }

        return sanitized;
    }

    private static bool IsReservedWindowsName(string name)
    {
        var normalized = name.TrimEnd('.', ' ').ToUpperInvariant();
        return normalized is "CON" or "PRN" or "AUX" or "NUL" ||
            (normalized.Length == 4 &&
             (normalized.StartsWith("COM", StringComparison.Ordinal) ||
              normalized.StartsWith("LPT", StringComparison.Ordinal)) &&
             normalized[3] is >= '1' and <= '9');
    }

    private static DownloadResult MoveToFinalPath(
        string temporaryPath,
        string directory,
        string fileName,
        long bytesDownloaded)
    {
        var extension = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);

        for (var suffix = 0; ; suffix++)
        {
            var candidateName = suffix == 0 ? fileName : $"{baseName} ({suffix}){extension}";
            var candidatePath = Path.Combine(directory, candidateName);
            if (File.Exists(candidatePath))
            {
                continue;
            }

            try
            {
                File.Move(temporaryPath, candidatePath);
                return new DownloadResult(candidatePath, bytesDownloaded);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
            }
        }
    }

    private sealed record DownloadMetadata(
        bool SupportsRanges,
        long? ContentLength,
        string? FileName,
        EntityTagHeaderValue? EntityTag = null,
        DateTimeOffset? LastModified = null)
    {
        public static DownloadMetadata Empty { get; } = new(false, null, null);
    }

    private sealed record DownloadSegment(long Start, long End)
    {
        public long Length => End - Start + 1;
    }

    private sealed class RangeNotSupportedException : Exception
    {
    }
}

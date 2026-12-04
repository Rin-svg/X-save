using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyperFetch.Core.Downloads;

namespace HyperFetch.Downloads;

public sealed class HttpDownloadService : IDownloadService
{
    private static readonly JsonSerializerOptions ResumeJsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly HttpClient _httpClient;
    private readonly HttpDownloadOptions _options;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _downloadLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _throttleLock = new();
    private readonly Stopwatch _throttleClock = Stopwatch.StartNew();
    private double _availableThrottleBytes;

    public HttpDownloadService(HttpClient httpClient, HttpDownloadOptions? options = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? new HttpDownloadOptions();
        _options.Validate();
    }

    private async Task WaitForBandwidthAsync(int bytes, CancellationToken cancellationToken)
    {
        var limit = _options.GlobalMaxDownloadBytesPerSecond;
        if (limit <= 0)
        {
            return;
        }

        while (true)
        {
            int delayMilliseconds;
            lock (_throttleLock)
            {
                var elapsedMilliseconds = _throttleClock.ElapsedMilliseconds;
                if (elapsedMilliseconds > 0)
                {
                    _throttleClock.Restart();
                    _availableThrottleBytes = Math.Min(
                        limit,
                        _availableThrottleBytes + (limit * elapsedMilliseconds / 1000d));
                }

                if (_availableThrottleBytes >= bytes)
                {
                    _availableThrottleBytes -= bytes;
                    return;
                }

                delayMilliseconds = (int)Math.Clamp(
                    Math.Ceiling((bytes - _availableThrottleBytes) * 1000d / limit),
                    1,
                    1000);
            }

            await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
        }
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
        if (metadata.SupportsRanges &&
            metadata.ContentLength >= _options.MinimumSegmentedSizeBytes)
        {
            return await DownloadWithRangesAsync(
                request,
                fileName,
                metadata,
                progress,
                cancellationToken).ConfigureAwait(false);
        }

        return await DownloadSingleAsync(
            request.Source,
            request.DestinationDirectory,
            fileName,
            progress,
            cancellationToken,
            usedSingleConnectionFallback: !metadata.SupportsRanges).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DownloadRequest>> GetResumableDownloadsAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Path.GetFullPath(destinationDirectory);
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var requests = new List<DownloadRequest>();
        foreach (var statePath in Directory.EnumerateFiles(directory, "*.part.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = await LoadResumeStateAsync(statePath, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"Le journal de reprise « {Path.GetFileName(statePath)} » est vide.");
            var partialPath = statePath[..^".json".Length];

            if (!File.Exists(partialPath) ||
                new FileInfo(partialPath).Length != state.TotalBytes ||
                string.IsNullOrWhiteSpace(state.Validator) ||
                state.CompletedSegments is null ||
                !Uri.TryCreate(state.Source, UriKind.Absolute, out var source) ||
                (source.Scheme != Uri.UriSchemeHttp && source.Scheme != Uri.UriSchemeHttps))
            {
                continue;
            }

            var request = new DownloadRequest(source, directory, state.FileName);
            request.Validate();
            requests.Add(request);
        }

        return requests;
    }

    public async Task DiscardPartialDownloadAsync(
        DownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var directory = Path.GetFullPath(request.DestinationDirectory);
        if (!Directory.Exists(directory))
        {
            return;
        }

        var sourceKey = GetSourceKey(request.Source);
        var partialPaths = Directory.EnumerateFiles(directory, $"*.{sourceKey}.part")
            .Concat(Directory.EnumerateFiles(directory, $"*.{sourceKey}.part.json")
                .Select(statePath => statePath[..^".json".Length]))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var partialPath in partialPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var gate = _downloadLocks.GetOrAdd(partialPath, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                foreach (var path in new[] { partialPath, partialPath + ".json", partialPath + ".json.tmp" })
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private static bool MatchesValidator(string validator, HttpResponseMessage response)
    {
        if (EntityTagHeaderValue.TryParse(validator, out _))
        {
            return response.Headers.ETag is null || validator == response.Headers.ETag.ToString();
        }

        return !DateTimeOffset.TryParse(validator, out var lastModified) ||
            response.Content.Headers.LastModified is null ||
            response.Content.Headers.LastModified.Value == lastModified;
    }

    private async Task<DownloadResult> DownloadWithRangesAsync(
        DownloadRequest request,
        string fileName,
        DownloadMetadata metadata,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sourceKey = GetSourceKey(request.Source);
        var directory = Path.GetFullPath(request.DestinationDirectory);
        var partialPath = Path.Combine(directory, $".{fileName}.{sourceKey}.part");
        var statePath = partialPath + ".json";
        var gate = _downloadLocks.GetOrAdd(partialPath, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var totalBytes = metadata.ContentLength!.Value;
            var segmentCount = checked((int)((totalBytes + _options.SegmentSizeBytes - 1) / _options.SegmentSizeBytes));
            var validator = GetValidator(metadata);
            var state = await LoadResumeStateAsync(statePath, cancellationToken).ConfigureAwait(false);

            var canResume = state is not null &&
                state.Source == request.Source.AbsoluteUri &&
                state.TotalBytes == totalBytes &&
                state.SegmentSizeBytes == _options.SegmentSizeBytes &&
                state.Validator is not null &&
                state.Validator == validator &&
                File.Exists(partialPath) &&
                new FileInfo(partialPath).Length == totalBytes &&
                state.CompletedSegments is not null &&
                state.CompletedSegments.All(segment => segment >= 0 && segment < segmentCount);

            if (!canResume)
            {
                if (File.Exists(partialPath))
                {
                    File.Delete(partialPath);
                }

                if (File.Exists(statePath))
                {
                    File.Delete(statePath);
                }

                state = new ResumeState(
                    request.Source.AbsoluteUri,
                    totalBytes,
                    _options.SegmentSizeBytes,
                    validator,
                    fileName,
                    []);
            }

            var activeState = state!;
            var completed = (activeState.CompletedSegments ?? []).ToHashSet();
            try
            {
                await DownloadSegmentsAsync(
                    request.Source,
                    partialPath,
                    statePath,
                    activeState,
                    completed,
                    validator,
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (RangeNotSupportedException)
            {
                if (File.Exists(partialPath))
                {
                    File.Delete(partialPath);
                }

                if (File.Exists(statePath))
                {
                    File.Delete(statePath);
                }

                return await DownloadSingleAsync(
                    request.Source,
                    directory,
                    fileName,
                    progress,
                    cancellationToken,
                    usedSingleConnectionFallback: true).ConfigureAwait(false);
            }

            return CompleteDownload(partialPath, statePath, directory, fileName, totalBytes);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task DownloadSegmentsAsync(
        Uri source,
        string partialPath,
        string statePath,
        ResumeState state,
        HashSet<int> completedSegments,
        string? validator,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        var segments = Enumerable.Range(0, SegmentCount(state.TotalBytes, state.SegmentSizeBytes))
            .Where(index => !completedSegments.Contains(index))
            .ToArray();
        var queue = new ConcurrentQueue<int>(segments);
        var transferred = completedSegments.Sum(index => SegmentLength(index, state.TotalBytes, state.SegmentSizeBytes));
        var workerCount = Math.Min(_options.MaxConnections, Math.Max(segments.Length, 1));
        var stateLock = new SemaphoreSlim(1, 1);
        var ifRange = CreateIfRangeValidator(validator);

        await using var output = new FileStream(
            partialPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.Read,
            _options.BufferSizeBytes,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        output.SetLength(state.TotalBytes);

        await SaveResumeStateAsync(statePath, state with
        {
            CompletedSegments = completedSegments.Order().ToArray()
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            var workers = Enumerable.Range(0, workerCount)
                .Select(_ => DownloadSegmentsWorkerAsync(
                    source,
                    output,
                    statePath,
                    state,
                    queue,
                    completedSegments,
                    stateLock,
                    validator,
                    ifRange,
                    bytes => Interlocked.Add(ref transferred, bytes),
                    progress,
                    workerCount,
                    cancellationToken));

            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            await stateLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await SaveResumeStateAsync(statePath, state with
                {
                    CompletedSegments = completedSegments.Order().ToArray()
                }, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                stateLock.Release();
                stateLock.Dispose();
            }
        }
    }

    private async Task DownloadSegmentsWorkerAsync(
        Uri source,
        FileStream output,
        string statePath,
        ResumeState state,
        ConcurrentQueue<int> queue,
        HashSet<int> completedSegments,
        SemaphoreSlim stateLock,
        string? validator,
        RangeConditionHeaderValue? ifRange,
        Func<long, long> addTransferred,
        IProgress<DownloadProgress>? progress,
        int workerCount,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[_options.BufferSizeBytes];
        var outputHandle = output.SafeFileHandle;

        while (queue.TryDequeue(out var segmentIndex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = (long)segmentIndex * state.SegmentSizeBytes;
            var length = SegmentLength(segmentIndex, state.TotalBytes, state.SegmentSizeBytes);
            var end = start + length - 1;

            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            request.Headers.Range = new RangeHeaderValue(start, end);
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
            if (contentRange?.From != start ||
                contentRange.To != end ||
                contentRange.Length != state.TotalBytes)
            {
                throw new RangeNotSupportedException();
            }

            if (validator is not null && !MatchesValidator(validator, response))
            {
                throw new RangeNotSupportedException();
            }

            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            var position = start;
            var remainingBytes = length;
            while (remainingBytes > 0)
            {
                var bytesRead = await input.ReadAsync(
                    buffer.AsMemory(0, (int)Math.Min(buffer.Length, remainingBytes)),
                    cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0)
                {
                    throw new InvalidDataException("Le serveur a interrompu un segment avant son terme.");
                }

                await WaitForBandwidthAsync(bytesRead, cancellationToken).ConfigureAwait(false);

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
                    state.TotalBytes,
                    workerCount,
                    IsSegmented: true));
            }

            if (await input.ReadAsync(buffer.AsMemory(0, 1), CancellationToken.None).ConfigureAwait(false) != 0)
            {
                throw new InvalidDataException("Le serveur a envoyé plus de données que la plage demandée.");
            }

            RandomAccess.FlushToDisk(outputHandle);
            await stateLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                completedSegments.Add(segmentIndex);
                await SaveResumeStateAsync(statePath, state with
                {
                    CompletedSegments = completedSegments.Order().ToArray()
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                stateLock.Release();
            }
        }
    }

    private async Task<DownloadResult> DownloadSingleAsync(
        Uri source,
        string directory,
        string fileName,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        bool usedSingleConnectionFallback = false)
    {
        var partialPath = Path.Combine(directory, $".{fileName}.{Guid.NewGuid():N}.part");

        try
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
            long bytesReceived = 0;
            await using (var output = new FileStream(
                partialPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                _options.BufferSizeBytes,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[_options.BufferSizeBytes];
                while (true)
                {
                    var bytesRead = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        break;
                    }

                    await WaitForBandwidthAsync(bytesRead, cancellationToken).ConfigureAwait(false);
                    await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    bytesReceived += bytesRead;
                    progress?.Report(new DownloadProgress(
                        bytesReceived,
                        totalBytes,
                        ActiveConnections: 1,
                        IsSegmented: false,
                        usedSingleConnectionFallback));
                }

                if (totalBytes is not null && bytesReceived != totalBytes)
                {
                    throw new InvalidDataException("Le téléchargement ne correspond pas à la taille annoncée par le serveur.");
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            var result = CompleteDownload(partialPath, null, directory, fileName, bytesReceived);
            return result with { UsedSingleConnectionFallback = usedSingleConnectionFallback };
        }
        catch
        {
            if (File.Exists(partialPath))
            {
                File.Delete(partialPath);
            }

            throw;
        }
    }


   

    private async Task<DownloadMetadata> ProbeAsync(Uri source, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, source);
        using var response = await _httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            return DownloadMetadata.Empty;

        response.EnsureSuccessStatusCode();

        var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Contains("application/xhtml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Réponse HTML reçue – ce n’est pas un fichier direct. Utilisez l’onglet YouTube / Média.");
        }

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
    // Dans DownloadAsync, juste après request.Validate() et Directory.CreateDirectory :
    // (ajouter le contrôle routeur si appelé depuis UI, mais la protection HEAD suffit)
    private static string? GetValidator(DownloadMetadata metadata)
    {
        if (metadata.EntityTag is { IsWeak: false } entityTag)
        {
            return entityTag.ToString();
        }

        return metadata.LastModified?.ToString("R");
    }

    private static RangeConditionHeaderValue? CreateIfRangeValidator(string? validator)
    {
        if (validator is null)
        {
            return null;
        }

        return EntityTagHeaderValue.TryParse(validator, out var entityTag)
            ? new RangeConditionHeaderValue(entityTag)
            : DateTimeOffset.TryParse(validator, out var lastModified)
                ? new RangeConditionHeaderValue(lastModified)
                : null;
    }

    private static async Task<ResumeState?> LoadResumeStateAsync(
        string statePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(statePath))
        {
            return null;
        }

        await using var stream = new FileStream(
            statePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        try
        {
            return await JsonSerializer.DeserializeAsync<ResumeState>(
                stream,
                ResumeJsonOptions,
                cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("Le journal de reprise est vide.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Le journal de reprise est invalide et ne peut pas être utilisé.", exception);
        }
    }

    private static async Task SaveResumeStateAsync(
        string statePath,
        ResumeState state,
        CancellationToken cancellationToken)
    {
        var temporaryStatePath = statePath + ".tmp";
        await using (var stream = new FileStream(
            temporaryStatePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await JsonSerializer.SerializeAsync(
                stream,
                state,
                ResumeJsonOptions,
                cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporaryStatePath, statePath, overwrite: true);
    }

    private static int SegmentCount(long totalBytes, int segmentSizeBytes) =>
        checked((int)((totalBytes + segmentSizeBytes - 1) / segmentSizeBytes));

    private static long SegmentLength(int index, long totalBytes, int segmentSizeBytes) =>
        Math.Min(segmentSizeBytes, totalBytes - (long)index * segmentSizeBytes);

    private static DownloadResult CompleteDownload(
        string partialPath,
        string? statePath,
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
                File.Move(partialPath, candidatePath);
                if (statePath is not null && File.Exists(statePath))
                {
                    File.Delete(statePath);
                }

                return new DownloadResult(candidatePath, bytesDownloaded);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
            }
        }
    }

    private static string GetFileName(Uri source)
    {
        var escapedPath = source.GetComponents(UriComponents.Path, UriFormat.Unescaped);
        var lastSegment = escapedPath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return string.IsNullOrWhiteSpace(lastSegment) ? "download" : lastSegment;
    }

    private static string GetSourceKey(Uri source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.AbsoluteUri)))[..16];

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

        if (IsReservedWindowsName(Path.GetFileNameWithoutExtension(sanitized)))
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

    private sealed record DownloadMetadata(
        bool SupportsRanges,
        long? ContentLength,
        string? FileName,
        EntityTagHeaderValue? EntityTag = null,
        DateTimeOffset? LastModified = null)
    {
        public static DownloadMetadata Empty { get; } = new(false, null, null);
    }

    private sealed record ResumeState(
        string Source,
        long TotalBytes,
        int SegmentSizeBytes,
        string? Validator,
        string FileName,
        int[] CompletedSegments);

    private sealed class RangeNotSupportedException : Exception
    {
    }
}

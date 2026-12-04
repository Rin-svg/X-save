using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using HyperFetch.Core.Sharing;
using Microsoft.Extensions.Logging;

namespace HyperFetch.Infrastructure;

public sealed class LocalFileSharingService : ILocalFileSharingService
{
    private const int DefaultDiscoveryPort = 45873;
    private const int MaximumRequestLineLength = 4096;
    private const int MaximumHeaderLineLength = 8192;
    private const int MaximumHeaderCount = 32;
    private const int MaximumFileListBytes = 1024 * 1024;
    private static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly ILogger<LocalFileSharingService> _logger;
    private readonly int _discoveryPort;
    private readonly Guid _instanceId = Guid.NewGuid();
    private readonly ConcurrentDictionary<string, SharedFileEntry> _sharedFiles = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PeerEntry> _peers = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdown = new();
    private TcpListener? _listener;
    private UdpClient? _discoveryClient;
    private Task? _acceptLoop;
    private Task? _receiveLoop;
    private Task? _announceLoop;
    private int _started;
    private int _disposed;

    public LocalFileSharingService(
        ILogger<LocalFileSharingService> logger,
        int discoveryPort = DefaultDiscoveryPort)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (discoveryPort is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(discoveryPort));
        }

        _discoveryPort = discoveryPort;
    }

    public bool IsRunning => Volatile.Read(ref _started) == 1;

    public int Port => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? 0;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            return Task.CompletedTask;
        }

        try
        {
            _listener = new TcpListener(IPAddress.Any, 0);
            _listener.Start();
            if (_discoveryPort > 0)
            {
                _discoveryClient = new UdpClient(new IPEndPoint(IPAddress.Any, _discoveryPort))
                {
                    EnableBroadcast = true
                };
                _receiveLoop = ReceiveAnnouncementsAsync(_shutdown.Token);
                _announceLoop = AnnouncePeriodicallyAsync(_shutdown.Token);
            }

            _acceptLoop = AcceptClientsAsync(_shutdown.Token);
            return Task.CompletedTask;
        }
        catch
        {
            Interlocked.Exchange(ref _started, 0);
            _listener?.Stop();
            _listener = null;
            _discoveryClient?.Dispose();
            _discoveryClient = null;
            throw;
        }
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _started, 0) == 0)
        {
            return;
        }

        _shutdown.Cancel();
        _listener?.Stop();
        _discoveryClient?.Dispose();
        _discoveryClient = null;

        var loops = new[] { _acceptLoop, _receiveLoop, _announceLoop }
            .Where(task => task is not null)
            .Cast<Task>()
            .ToArray();
        try
        {
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (_shutdown.IsCancellationRequested)
        {
        }

        _acceptLoop = null;
        _receiveLoop = null;
        _announceLoop = null;
        _listener = null;
        _peers.Clear();
    }

    public IReadOnlyList<LocalSharePeer> GetPeers()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (id, peer) in _peers)
        {
            if (now - peer.LastSeen > PeerTimeout)
            {
                _peers.TryRemove(id, out _);
            }
        }

        return _peers.Values
            .Select(peer => peer.Peer)
            .OrderBy(peer => peer.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<LocalSharedFile> GetSharedFiles() =>
        _sharedFiles.Values
            .Select(entry => entry.Metadata)
            .OrderBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

    public IReadOnlyList<LocalSharedFile> AddSharedFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            var fullPath = Path.GetFullPath(path);
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                throw new FileNotFoundException("Le fichier à partager n’existe pas.", fullPath);
            }

            if (_sharedFiles.Values.Any(
                    entry => string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var metadata = new LocalSharedFile(Guid.NewGuid().ToString("N"), info.Name, info.Length);
            _sharedFiles.TryAdd(metadata.Id, new SharedFileEntry(fullPath, metadata));
        }

        return GetSharedFiles();
    }

    public IReadOnlyList<LocalSharedFile> RemoveSharedFile(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        _sharedFiles.TryRemove(id, out _);
        return GetSharedFiles();
    }

    public async Task<IReadOnlyList<LocalSharedFile>> GetPeerFilesAsync(
        LocalSharePeer peer,
        CancellationToken cancellationToken = default)
    {
        ValidatePeer(peer);
        using var response = await HttpClient.GetAsync(
            BuildPeerUri(peer, "/xsave/v1/files"),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > MaximumFileListBytes)
        {
            throw new InvalidDataException("La liste distante de fichiers est trop volumineuse.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + read > MaximumFileListBytes)
            {
                throw new InvalidDataException("La liste distante de fichiers est trop volumineuse.");
            }

            memory.Write(buffer, 0, read);
        }

        var files = JsonSerializer.Deserialize<LocalSharedFile[]>(memory.ToArray(), JsonOptions)
            ?? throw new InvalidDataException("La liste distante de fichiers est invalide.");
        foreach (var file in files)
        {
            ValidateFileMetadata(file);
        }

        return files;
    }

    public async Task<string> DownloadFileAsync(
        LocalSharePeer peer,
        LocalSharedFile file,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ValidatePeer(peer);
        ValidateFileMetadata(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var directory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".xsave-{Guid.NewGuid():N}.part");
        try
        {
            using var response = await HttpClient.GetAsync(
                BuildPeerUri(peer, $"/xsave/v1/files/{file.Id}"),
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } contentLength &&
                contentLength != file.Length)
            {
                throw new InvalidDataException("La taille du fichier distant ne correspond pas à sa description.");
            }

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken)
                             .ConfigureAwait(false))
            await using (var target = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             81920,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (target.Length != file.Length)
                {
                    throw new InvalidDataException("Le fichier reçu est incomplet.");
                }
            }

            var safeName = Path.GetFileName(file.Name);
            for (var suffix = 0; ; suffix++)
            {
                var name = AddCollisionSuffix(safeName, suffix);
                var destination = Path.Combine(directory, name);
                try
                {
                    File.Move(temporaryPath, destination);
                    return destination;
                }
                catch (IOException) when (File.Exists(destination))
                {
                }
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _shutdown.Dispose();
    }

    private async Task AcceptClientsAsync(CancellationToken cancellationToken)
    {
        var listener = _listener ?? throw new InvalidOperationException("Le serveur de partage n’est pas démarré.");
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            try
            {
                if (client.Client.RemoteEndPoint is not IPEndPoint remote ||
                    !IsLocalNetworkAddress(remote.Address))
                {
                    await WriteResponseAsync(client.GetStream(), 403, "Forbidden", [], "text/plain", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                var stream = client.GetStream();
                using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                var requestLine = await ReadLineAsync(stream, MaximumRequestLineLength, headerTimeout.Token)
                    .ConfigureAwait(false);
                if (requestLine is null)
                {
                    return;
                }

                for (var count = 0; count < MaximumHeaderCount; count++)
                {
                    var header = await ReadLineAsync(stream, MaximumHeaderLineLength, headerTimeout.Token)
                        .ConfigureAwait(false);
                    if (string.IsNullOrEmpty(header))
                    {
                        break;
                    }

                    if (count == MaximumHeaderCount - 1)
                    {
                        await WriteResponseAsync(stream, 431, "Request Header Fields Too Large", [],
                            "text/plain", cancellationToken).ConfigureAwait(false);
                        return;
                    }
                }

                var request = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (request.Length != 3 || request[0] != "GET" || request[2] != "HTTP/1.1")
                {
                    await WriteResponseAsync(stream, 400, "Bad Request", [], "text/plain", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                if (request[1] == "/xsave/v1/files")
                {
                    var body = JsonSerializer.SerializeToUtf8Bytes(GetSharedFiles(), JsonOptions);
                    await WriteResponseAsync(stream, 200, "OK", body, "application/json", cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                const string filePrefix = "/xsave/v1/files/";
                if (request[1].StartsWith(filePrefix, StringComparison.Ordinal) &&
                    Guid.TryParseExact(request[1][filePrefix.Length..], "N", out _))
                {
                    var id = request[1][filePrefix.Length..];
                    if (!_sharedFiles.TryGetValue(id, out var entry) || !File.Exists(entry.Path))
                    {
                        await WriteResponseAsync(stream, 404, "Not Found", [], "text/plain", cancellationToken)
                            .ConfigureAwait(false);
                        return;
                    }

                    await WriteFileResponseAsync(stream, entry, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await WriteResponseAsync(stream, 404, "Not Found", [], "text/plain", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                _logger.LogDebug("Timed out reading a local sharing request");
            }
            catch (Exception exception) when (
                exception is IOException or SocketException or UnauthorizedAccessException)
            {
                _logger.LogDebug(exception, "Local sharing request failed");
            }
        }
    }

    private async Task WriteFileResponseAsync(
        Stream responseStream,
        SharedFileEntry entry,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(entry.Path);
        var header = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n" +
                     $"Content-Length: {info.Length}\r\nConnection: close\r\n\r\n";
        await responseStream.WriteAsync(Encoding.ASCII.GetBytes(header), cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(
            entry.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await file.CopyToAsync(responseStream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(
        Stream stream,
        int statusCode,
        string reason,
        byte[] body,
        string contentType,
        CancellationToken cancellationToken)
    {
        var header = $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: {contentType}\r\n" +
                     $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), cancellationToken).ConfigureAwait(false);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ReceiveAnnouncementsAsync(CancellationToken cancellationToken)
    {
        var client = _discoveryClient ?? throw new InvalidOperationException("La découverte réseau n’est pas démarrée.");
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await client.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (!IsLocalNetworkAddress(result.RemoteEndPoint.Address))
            {
                continue;
            }

            try
            {
                var announcement = JsonSerializer.Deserialize<DiscoveryAnnouncement>(result.Buffer, JsonOptions);
                if (announcement is null ||
                    announcement.Version != 1 ||
                    announcement.Id == _instanceId ||
                    announcement.Port is < 1 or > 65535 ||
                    announcement.SharedFileCount is < 0 or > 10000 ||
                    string.IsNullOrWhiteSpace(announcement.DeviceName))
                {
                    continue;
                }

                var peer = new LocalSharePeer(
                    announcement.Id.ToString("N"),
                    announcement.DeviceName.Trim(),
                    result.RemoteEndPoint.Address.ToString(),
                    announcement.Port,
                    announcement.SharedFileCount);
                _peers[peer.Id] = new PeerEntry(peer, DateTimeOffset.UtcNow);
                await SendAnnouncementAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException exception)
            {
                _logger.LogDebug(exception, "Ignored invalid local sharing announcement");
            }
        }
    }

    private async Task AnnouncePeriodicallyAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await SendAnnouncementAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendAnnouncementAsync(CancellationToken cancellationToken)
    {
        var client = _discoveryClient;
        if (client is null)
        {
            return;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            new DiscoveryAnnouncement(
                1,
                _instanceId,
                Environment.MachineName,
                Port,
                GetSharedFiles().Count),
            JsonOptions);
        try
        {
            await client.SendAsync(
                bytes,
                new IPEndPoint(IPAddress.Broadcast, _discoveryPort),
                cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(exception, "Could not broadcast the local sharing announcement");
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static async Task<string?> ReadLineAsync(
        Stream stream,
        int maximumLength,
        CancellationToken cancellationToken)
    {
        using var line = new MemoryStream();
        var buffer = new byte[1];
        while (line.Length < maximumLength)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return line.Length == 0 ? null : Encoding.ASCII.GetString(line.ToArray());
            }

            if (buffer[0] == '\n')
            {
                var bytes = line.ToArray();
                var length = bytes.Length > 0 && bytes[^1] == '\r' ? bytes.Length - 1 : bytes.Length;
                return Encoding.ASCII.GetString(bytes, 0, length);
            }

            line.WriteByte(buffer[0]);
        }

        throw new InvalidDataException("La requête HTTP locale est trop longue.");
    }

    private static Uri BuildPeerUri(LocalSharePeer peer, string path)
    {
        if (!IPAddress.TryParse(peer.Address, out var address))
        {
            throw new ArgumentException("L’adresse du pair est invalide.", nameof(peer));
        }

        return new UriBuilder(Uri.UriSchemeHttp, address.ToString(), peer.Port, path).Uri;
    }

    private static void ValidatePeer(LocalSharePeer peer)
    {
        ArgumentNullException.ThrowIfNull(peer);
        if (!Guid.TryParseExact(peer.Id, "N", out _) ||
            !IPAddress.TryParse(peer.Address, out var address) ||
            !IsLocalNetworkAddress(address) ||
            peer.Port is < 1 or > 65535)
        {
            throw new ArgumentException("Le pair n’est pas une adresse valide du réseau local.", nameof(peer));
        }
    }

    private static void ValidateFileMetadata(LocalSharedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!Guid.TryParseExact(file.Id, "N", out _) ||
            string.IsNullOrWhiteSpace(file.Name) ||
            file.Name != Path.GetFileName(file.Name) ||
            file.Name.Contains('/') ||
            file.Name.Contains('\\') ||
            Path.IsPathRooted(file.Name) ||
            file.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            file.Name.Any(char.IsControl) ||
            file.Length < 0)
        {
            throw new InvalidDataException("Les métadonnées du fichier distant sont invalides.");
        }
    }

    private static bool IsLocalNetworkAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var remoteBytes = address.GetAddressBytes();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            foreach (var unicast in network.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is not { } mask)
                {
                    continue;
                }

                var localBytes = unicast.Address.GetAddressBytes();
                var maskBytes = mask.GetAddressBytes();
                if (Enumerable.Range(0, remoteBytes.Length)
                    .All(index => (remoteBytes[index] & maskBytes[index]) == (localBytes[index] & maskBytes[index])))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string AddCollisionSuffix(string fileName, int suffix)
    {
        if (suffix == 0)
        {
            return fileName;
        }

        var extension = Path.GetExtension(fileName);
        var name = Path.GetFileNameWithoutExtension(fileName);
        return $"{name} ({suffix}){extension}";
    }

    private sealed record SharedFileEntry(string Path, LocalSharedFile Metadata);

    private sealed record PeerEntry(LocalSharePeer Peer, DateTimeOffset LastSeen);

    private sealed record DiscoveryAnnouncement(
        int Version,
        Guid Id,
        string DeviceName,
        int Port,
        int SharedFileCount);
}

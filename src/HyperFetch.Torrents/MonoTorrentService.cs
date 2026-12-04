using System.Text.Json;
using HyperFetch.Core.Torrents;
using MonoTorrent;
using MonoTorrent.Client;

namespace HyperFetch.Torrents;

public sealed class MonoTorrentService : ITorrentService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _sync = new();
    private readonly ClientEngine _engine;
    private readonly string _cacheDirectory;
    private readonly string _manifestPath;
    private readonly SemaphoreSlim _manifestLock = new(1, 1);
    private readonly Dictionary<Guid, ManagedTorrent> _managers = [];
    private TorrentNetworkOptions _networkOptions;

    public MonoTorrentService(string? appDataDirectory = null, TorrentNetworkOptions? networkOptions = null)
    {
        _networkOptions = networkOptions ?? new TorrentNetworkOptions();
        var root = appDataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HyperFetch");
        _cacheDirectory = Path.Combine(root, "Torrents");
        _manifestPath = Path.Combine(_cacheDirectory, "library.json");
        Directory.CreateDirectory(_cacheDirectory);

        var builder = new EngineSettingsBuilder
        {
            CacheDirectory = Path.Combine(_cacheDirectory, "cache"),
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            UsePartialFiles = true,
            MaximumDownloadRate = (int)Math.Min(_networkOptions.MaximumDownloadRate, int.MaxValue)
        };
        Directory.CreateDirectory(builder.CacheDirectory);
        _engine = new ClientEngine(builder.ToSettings());
    }

    public async Task<TorrentSnapshot> OpenTorrentAsync(
        string torrentPath,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(torrentPath);
        var sourcePath = Path.GetFullPath(torrentPath);
        TorrentPathValidator.ValidateTorrentFileSize(new FileInfo(sourcePath).Length);
        var torrentId = Guid.NewGuid();
        var cachedPath = GetCachedTorrentPath(torrentId);
        File.Copy(sourcePath, cachedPath);

        TorrentManager? manager = null;
        var registered = false;
        try
        {
            var torrent = await LoadValidatedTorrentAsync(cachedPath);
            cancellationToken.ThrowIfCancellationRequested();

            var destination = PrepareDestination(destinationDirectory);
            manager = await _engine.AddAsync(torrent, destination, CreateTorrentSettings());
            var managed = Register(manager, TorrentSource.FromFile(cachedPath, destination), torrentId);
            registered = true;
            await manager.StartAsync();
            await SaveManifestAsync(cancellationToken);
            return CreateSnapshot(managed);
        }
        catch
        {
            if (registered && manager is not null)
            {
                lock (_sync)
                {
                    _managers.Remove(torrentId);
                }

                await StopManagerAsync(manager);

                await _engine.RemoveAsync(manager, RemoveMode.CacheDataOnly);
            }

            if (registered)
            {
                await SaveManifestAsync(CancellationToken.None);
            }

            if (File.Exists(cachedPath))
            {
                File.Delete(cachedPath);
            }

            throw;
        }
    }

    public async Task<TorrentSnapshot> OpenMagnetAsync(
        string magnetUri,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(magnetUri);
        if (!MagnetLink.TryParse(magnetUri, out var magnetLink))
        {
            throw new ArgumentException("Lien magnet invalide.", nameof(magnetUri));
        }

        var destination = PrepareDestination(destinationDirectory);
        var metadata = await _engine.DownloadMetadataAsync(magnetLink, cancellationToken);
        var torrent = LoadValidatedTorrent(metadata);
        var torrentId = Guid.NewGuid();
        var cachedPath = GetCachedTorrentPath(torrentId);
        await File.WriteAllBytesAsync(cachedPath, metadata.ToArray(), cancellationToken);

        TorrentManager? manager = null;
        var registered = false;
        try
        {
            manager = await _engine.AddAsync(torrent, destination, CreateTorrentSettings());
            await AddMagnetTrackersAsync(manager, magnetLink);
            var managed = Register(manager, TorrentSource.FromMagnet(magnetUri, cachedPath, destination), torrentId);
            registered = true;
            await manager.StartAsync();
            await SaveManifestAsync(cancellationToken);
            return CreateSnapshot(managed);
        }
        catch
        {
            if (manager is not null)
            {
                if (registered)
                {
                    lock (_sync)
                    {
                        _managers.Remove(torrentId);
                    }
                }

                await StopManagerAsync(manager);

                await _engine.RemoveAsync(manager, RemoveMode.CacheDataOnly);
            }

            if (registered)
            {
                await SaveManifestAsync(CancellationToken.None);
            }

            if (File.Exists(cachedPath))
            {
                File.Delete(cachedPath);
            }

            throw;
        }
    }

    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_manifestPath))
        {
            return;
        }

        await using var stream = File.OpenRead(_manifestPath);
        var entries = await JsonSerializer.DeserializeAsync<List<PersistedTorrent>>(
            stream,
            JsonOptions,
            cancellationToken) ?? [];
        if (entries.Select(entry => entry.Id).Distinct().Count() != entries.Count)
        {
            throw new InvalidDataException("Le fichier de reprise contient des identifiants de torrent en double.");
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Id == Guid.Empty)
            {
                continue;
            }

            lock (_sync)
            {
                if (_managers.ContainsKey(entry.Id))
                {
                    continue;
                }
            }

            var destination = PrepareDestination(entry.DestinationDirectory);
            TorrentManager? manager = null;
            ManagedTorrent? managed = null;
            try
            {
                TorrentSource source;
                if (entry.MagnetUri is { } magnetUri)
                {
                    if (!MagnetLink.TryParse(magnetUri, out var magnet))
                    {
                        throw new InvalidDataException("Le fichier de reprise contient un lien magnet invalide.");
                    }

                    var safeTorrentPath = GetCachedTorrentPath(entry.Id);
                    if (entry.TorrentFilePath is { } cachedPath && !PathEquals(cachedPath, safeTorrentPath))
                    {
                        throw new InvalidDataException("Le fichier de reprise référence un torrent hors du cache autorisé.");
                    }

                    Torrent torrent;
                    if (File.Exists(safeTorrentPath))
                    {
                        torrent = await LoadValidatedTorrentAsync(safeTorrentPath);
                    }
                    else
                    {
                        var metadata = await _engine.DownloadMetadataAsync(magnet, cancellationToken);
                        torrent = LoadValidatedTorrent(metadata);
                        await File.WriteAllBytesAsync(safeTorrentPath, metadata.ToArray(), cancellationToken);
                    }

                    manager = await _engine.AddAsync(torrent, destination, CreateTorrentSettings());
                    await AddMagnetTrackersAsync(manager, magnet);
                    source = TorrentSource.FromMagnet(magnetUri, safeTorrentPath, destination);
                }
                else if (entry.TorrentFilePath is { } torrentPath)
                {
                    var safeTorrentPath = GetCachedTorrentPath(entry.Id);
                    if (!PathEquals(torrentPath, safeTorrentPath))
                    {
                        throw new InvalidDataException("Le fichier de reprise référence un torrent hors du cache autorisé.");
                    }

                    if (!File.Exists(safeTorrentPath))
                    {
                        throw new FileNotFoundException(
                            "Un fichier torrent requis pour la reprise est introuvable.",
                            safeTorrentPath);
                    }

                    var torrent = await LoadValidatedTorrentAsync(safeTorrentPath);
                    manager = await _engine.AddAsync(torrent, destination, CreateTorrentSettings());
                    source = TorrentSource.FromFile(safeTorrentPath, destination);
                }
                else
                {
                    throw new InvalidDataException("Le fichier de reprise ne contient ni torrent ni lien magnet.");
                }

                managed = Register(manager, source, entry.Id);

                if (entry.SelectedFilePaths is not null)
                {
                    await ApplyFileSelectionAsync(manager, entry.SelectedFilePaths, cancellationToken);
                }

                await manager.StartAsync();
            }
            catch
            {
                if (managed is not null)
                {
                    lock (_sync)
                    {
                        _managers.Remove(entry.Id);
                    }
                }

                if (manager is not null)
                {
                    await StopManagerAsync(manager);

                    await _engine.RemoveAsync(manager, RemoveMode.CacheDataOnly);
                }

                throw;
            }
        }
    }

    public IReadOnlyList<TorrentSnapshot> GetTorrents()
    {
        lock (_sync)
        {
            return _managers.Values.Select(CreateSnapshot).ToList();
        }
    }

    public void ConfigureNetworkOptions(TorrentNetworkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_sync)
        {
            _networkOptions = options;
        }
    }

    public async Task PauseAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GetManaged(torrentId).Manager.PauseAsync();
    }

    public async Task ResumeAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GetManaged(torrentId).Manager.StartAsync();
    }

    public async Task StopAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await StopManagerAsync(GetManaged(torrentId).Manager, cancellationToken);
    }

    public async Task RemoveAsync(Guid torrentId, bool deleteData, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var managed = GetManaged(torrentId);
        await StopManagerAsync(managed.Manager, cancellationToken);

        var removeMode = deleteData
            ? RemoveMode.CacheDataAndDownloadedData
            : RemoveMode.CacheDataOnly;
        await _engine.RemoveAsync(managed.Manager, removeMode);

        lock (_sync)
        {
            _managers.Remove(torrentId);
        }

        if (managed.Source.TorrentFilePath is { } cachedPath && File.Exists(cachedPath))
        {
            File.Delete(cachedPath);
        }

        await SaveManifestAsync(cancellationToken);
    }

    public async Task HashCheckAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var manager = GetManaged(torrentId).Manager;
        await StopManagerAsync(manager, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await manager.HashCheckAsync(false);
    }

    public async Task SetFileSelectionAsync(
        Guid torrentId,
        IReadOnlyCollection<string> selectedFilePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedFilePaths);
        cancellationToken.ThrowIfCancellationRequested();
        var manager = GetManaged(torrentId).Manager;
        await ApplyFileSelectionAsync(manager, selectedFilePaths, cancellationToken);
        await SaveManifestAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await SaveManifestAsync(CancellationToken.None);
        TorrentManager[] managers;
        lock (_sync)
        {
            managers = _managers.Values.Select(managed => managed.Manager).ToArray();
        }

        foreach (var manager in managers)
        {
            await StopManagerAsync(manager);
        }

        await _engine.StopAllAsync();
        _manifestLock.Dispose();
    }

    private static async Task StopManagerAsync(
        TorrentManager manager,
        CancellationToken cancellationToken = default)
    {
        if (manager.State != TorrentState.Stopped)
        {
            await manager.StopAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token);
        try
        {
            while (manager.State != TorrentState.Stopped)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(25), linkedCancellation.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Le torrent n'a pas pu s'arrêter dans le délai imparti.");
        }
    }

    private ManagedTorrent Register(TorrentManager manager, TorrentSource source, Guid? id = null)
    {
        var managed = new ManagedTorrent(id ?? Guid.NewGuid(), manager, source);
        lock (_sync)
        {
            _managers.Add(managed.Id, managed);
        }

        return managed;
    }

    private ManagedTorrent GetManaged(Guid id)
    {
        lock (_sync)
        {
            if (_managers.TryGetValue(id, out var managed))
            {
                return managed;
            }
        }

        throw new KeyNotFoundException("Torrent introuvable.");
    }

    private TorrentSnapshot CreateSnapshot(ManagedTorrent managed)
    {
        var manager = managed.Manager;
        var files = manager.Files.Select(file => new TorrentFileSnapshot(
            file.Path,
            file.Length,
            file.BitField.PercentComplete / 100d,
            file.Priority != Priority.DoNotDownload)).ToList();
        var peers = manager.GetPeersAsync().GetAwaiter().GetResult()
            .Select(peer => new TorrentPeerSnapshot(
                peer.Uri?.ToString() ?? "Inconnu",
                peer.ClientApp.ToString(),
                peer.Monitor.DownloadRate,
                peer.Monitor.UploadRate))
            .ToList();

        return new TorrentSnapshot(
            managed.Id,
            manager.Torrent?.Name.ToString() ?? "Récupération des métadonnées",
            manager.State.ToString(),
            manager.Progress,
            manager.Monitor.DownloadRate,
            manager.Monitor.UploadRate,
            manager.Monitor.DataBytesReceived,
            manager.Monitor.DataBytesSent,
            files.Sum(file => file.Length),
            managed.Source.DestinationDirectory,
            files,
            peers,
            manager.Peers.Seeds,
            manager.Peers.Leechs);
    }

    private async Task SaveManifestAsync(CancellationToken cancellationToken)
    {
        await _manifestLock.WaitAsync(cancellationToken);
        try
        {
            List<PersistedTorrent> entries;
            lock (_sync)
            {
                entries = _managers.Values.Select(managed => new PersistedTorrent(
                    managed.Id,
                    managed.Source.MagnetUri,
                    managed.Source.TorrentFilePath,
                    managed.Source.DestinationDirectory,
                    managed.Manager.HasMetadata
                        ? managed.Manager.Files
                            .Where(file => file.Priority != Priority.DoNotDownload)
                            .Select(file => file.Path)
                            .ToList()
                        : null)).ToList();
            }

            var temporaryPath = $"{_manifestPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var stream = new FileStream(
                                 temporaryPath,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None,
                                 4096,
                                 FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, entries, JsonOptions, cancellationToken);
                    await stream.FlushAsync(cancellationToken);
                }

                File.Move(temporaryPath, _manifestPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    private static string PrepareDestination(string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        var fullPath = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    private string GetCachedTorrentPath(Guid torrentId) =>
        Path.Combine(_cacheDirectory, $"{torrentId:N}.torrent");

    private TorrentSettings CreateTorrentSettings()
    {
        TorrentNetworkOptions options;
        lock (_sync)
        {
            options = _networkOptions;
        }

        return new TorrentSettingsBuilder
        {
            AllowDht = options.EnableDht,
            AllowPeerExchange = options.EnablePeerExchange
        }.ToSettings();
    }

    private static async Task AddMagnetTrackersAsync(TorrentManager manager, MagnetLink magnetLink)
    {
        if (manager.TrackerManager.Private)
        {
            return;
        }

        var existingTrackers = manager.TrackerManager.Tiers
            .SelectMany(tier => tier.Trackers)
            .Select(tracker => tracker.Uri.AbsoluteUri)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var announceUrl in magnetLink.AnnounceUrls)
        {
            if (Uri.TryCreate(announceUrl, UriKind.Absolute, out var trackerUri) &&
                existingTrackers.Add(trackerUri.AbsoluteUri))
            {
                await manager.TrackerManager.AddTrackerAsync(trackerUri);
            }
        }
    }

    private static bool PathEquals(string first, string second) =>
        string.Equals(
            Path.GetFullPath(first),
            Path.GetFullPath(second),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static async Task<Torrent> LoadValidatedTorrentAsync(string path)
    {
        TorrentPathValidator.ValidateTorrentFileSize(new FileInfo(path).Length);
        var torrent = await Torrent.LoadAsync(path);
        ValidateTorrentMetadata(torrent);
        return torrent;
    }

    private static Torrent LoadValidatedTorrent(ReadOnlyMemory<byte> metadata)
    {
        TorrentPathValidator.ValidateTorrentFileSize(metadata.Length);
        var torrent = Torrent.Load(metadata.ToArray());
        ValidateTorrentMetadata(torrent);
        return torrent;
    }

    private static void ValidateTorrentMetadata(Torrent torrent)
    {
        TorrentPathValidator.ValidateFilePaths(torrent.Files.Select(file => file.Path));
        TorrentPathValidator.ValidateContentSize(torrent.Files.Select(file => file.Length));
    }

    private static async Task ApplyFileSelectionAsync(
        TorrentManager manager,
        IReadOnlyCollection<string> selectedFilePaths,
        CancellationToken cancellationToken)
    {
        var selected = selectedFilePaths.ToHashSet(StringComparer.Ordinal);
        var files = manager.Files.ToList();
        var knownPaths = files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        if (!selected.IsSubsetOf(knownPaths))
        {
            throw new InvalidDataException("La sélection de fichiers enregistrée est invalide.");
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await manager.SetFilePriorityAsync(
                file,
                selected.Contains(file.Path) ? Priority.Normal : Priority.DoNotDownload);
        }
    }

    private sealed record ManagedTorrent(Guid Id, TorrentManager Manager, TorrentSource Source);

    private sealed record TorrentSource(string? MagnetUri, string? TorrentFilePath, string DestinationDirectory)
    {
        public static TorrentSource FromMagnet(string magnetUri, string torrentFilePath, string destination) =>
            new(magnetUri, torrentFilePath, destination);

        public static TorrentSource FromFile(string torrentFilePath, string destination) =>
            new(null, torrentFilePath, destination);
    }

    private sealed record PersistedTorrent(
        Guid Id,
        string? MagnetUri,
        string? TorrentFilePath,
        string DestinationDirectory,
        List<string>? SelectedFilePaths);
}

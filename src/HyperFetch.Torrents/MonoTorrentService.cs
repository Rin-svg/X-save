using HyperFetch.Core.Torrents;
using MonoTorrent;
using MonoTorrent.Client;

namespace HyperFetch.Torrents;

public sealed class MonoTorrentService : ITorrentService
{
    private readonly object _sync = new();
    private readonly ClientEngine _engine;
    private readonly Dictionary<Guid, TorrentManager> _managers = [];

    public MonoTorrentService()
    {
        var builder = new EngineSettingsBuilder
        {
            AutoSaveLoadFastResume = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            UsePartialFiles = true
        };
        _engine = new ClientEngine(builder.ToSettings());
    }

    public async Task<TorrentSnapshot> OpenTorrentAsync(
        string torrentPath,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(torrentPath);
        ValidateDestination(destinationDirectory);

        await using var stream = File.OpenRead(torrentPath);
        var torrent = await Torrent.LoadAsync(stream);
        cancellationToken.ThrowIfCancellationRequested();

        TorrentPathValidator.ValidateFilePaths(torrent.Files.Select(file => file.Path));
        Directory.CreateDirectory(destinationDirectory);
        var manager = await _engine.AddAsync(torrent, destinationDirectory);
        await manager.StartAsync();
        var snapshot = Register(manager);
        return snapshot;
    }

    public async Task<TorrentSnapshot> OpenMagnetAsync(
        string magnetUri,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(magnetUri);
        ValidateDestination(destinationDirectory);

        if (!MagnetLink.TryParse(magnetUri, out var magnetLink))
        {
            throw new ArgumentException("Lien magnet invalide.", nameof(magnetUri));
        }

        Directory.CreateDirectory(destinationDirectory);
        await _engine.DownloadMetadataAsync(magnetLink, cancellationToken);
        var manager = await _engine.AddAsync(magnetLink, destinationDirectory);
        await manager.StartAsync();
        return Register(manager);
    }

    public IReadOnlyList<TorrentSnapshot> GetTorrents()
    {
        lock (_sync)
        {
            return _managers.Values.Select(CreateSnapshot).ToList();
        }
    }

    public async Task PauseAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GetManager(torrentId).PauseAsync();
    }

    public async Task ResumeAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GetManager(torrentId).StartAsync();
    }

    public async Task StopAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GetManager(torrentId).StopAsync();
    }

    public async Task RemoveAsync(Guid torrentId, bool deleteData, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var manager = GetManager(torrentId);
        var mode = deleteData
            ? RemoveMode.CacheDataAndDownloadedData
            : RemoveMode.CacheDataOnly;
        await _engine.RemoveAsync(manager, mode);

        lock (_sync)
        {
            _managers.Remove(torrentId);
        }
    }

    public async Task HashCheckAsync(Guid torrentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await GetManager(torrentId).HashCheckAsync(true);
    }

    public async ValueTask DisposeAsync()
    {
        await _engine.StopAllAsync();
    }

    private TorrentSnapshot Register(TorrentManager manager)
    {
        var id = Guid.NewGuid();
        lock (_sync)
        {
            _managers[id] = manager;
        }

        return CreateSnapshot(manager, id);
    }

    private TorrentManager GetManager(Guid torrentId)
    {
        lock (_sync)
        {
            if (_managers.TryGetValue(torrentId, out var manager))
            {
                return manager;
            }
        }

        throw new KeyNotFoundException("Torrent introuvable.");
    }

    private TorrentSnapshot CreateSnapshot(TorrentManager manager) =>
        CreateSnapshot(manager, FindId(manager));

    private TorrentSnapshot CreateSnapshot(TorrentManager manager, Guid id)
    {
        var files = manager.Files.Select(file => new TorrentFileSnapshot(
            file.Path,
            file.Length,
            file.BitField is null ? 0 : file.BitField.PercentComplete / 100d)).ToList();

        var peers = manager.GetPeersAsync().GetAwaiter().GetResult()
            .Select(peer => new TorrentPeerSnapshot(
                peer.Uri?.Host ?? "Inconnu",
                peer.ClientApp.ToString(),
                peer.Monitor.DownloadRate,
                peer.Monitor.UploadRate))
            .ToList();

        return new TorrentSnapshot(
            id,
            "Torrent",
            manager.State.ToString(),
            manager.Progress,
            _engine.TotalDownloadRate,
            _engine.TotalUploadRate,
            files.Sum(file => file.Length),
            manager.SavePath,
            files,
            peers,
            peers.Count(peer => peer.DownloadRate >= 0),
            peers.Count);
    }

    private Guid FindId(TorrentManager manager)
    {
        lock (_sync)
        {
            foreach (var pair in _managers)
            {
                if (ReferenceEquals(pair.Value, manager))
                {
                    return pair.Key;
                }
            }
        }

        return Guid.Empty;
    }

    private static void ValidateDestination(string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);
        var fullPath = Path.GetFullPath(destinationDirectory);
        if (fullPath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            return;
        }
    }
}

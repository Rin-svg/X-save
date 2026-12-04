namespace HyperFetch.Core.Torrents;

public sealed record TorrentNetworkOptions(
    bool EnableDht = true,
    bool EnablePeerExchange = true,
    long MaximumDownloadRate = 0);

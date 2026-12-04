namespace HyperFetch.Core.Sharing;

public sealed record LocalSharePeer(
    string Id,
    string DeviceName,
    string Address,
    int Port,
    int SharedFileCount)
{
    public string DisplayName => $"{DeviceName} ({Address}) - {SharedFileCount} fichier(s)";
}

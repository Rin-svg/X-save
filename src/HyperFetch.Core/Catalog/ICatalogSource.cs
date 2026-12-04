namespace HyperFetch.Core.Catalog;

public interface ICatalogSource
{
    Task<IReadOnlyList<CatalogEntry>> ReadAsync(
        Uri sourceUri,
        CancellationToken cancellationToken = default);
}

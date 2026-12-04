namespace HyperFetch.Core.Catalog;

public interface ICatalogSource
{
    string Name { get; }

    Task<IReadOnlyList<CatalogEntry>> ReadAsync(
        Uri sourceUri,
        CancellationToken cancellationToken = default);
}

using HyperFetch.Core.Catalog;
using HyperFetch.UI.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyperFetch.UI.Tests;

public sealed class CatalogViewModelTests
{
    [Fact]
    public async Task LoadSourceAsync_PaginatesAndFiltersCatalogEntries()
    {
        var source = new FakeCatalogSource(Enumerable.Range(1, 25)
            .Select(index => new CatalogEntry(
                $"Entry {index}",
                index == 25 ? "target phrase" : "description",
                null,
                []))
            .ToArray());
        var viewModel = CreateViewModel([source], (_, _) => Task.CompletedTask);
        viewModel.SourceUrl = "https://feeds.example.test/catalog.xml";

        await viewModel.LoadSourceCommand.ExecuteAsync(CancellationToken.None);

        Assert.Equal(20, viewModel.Entries.Count);
        Assert.Equal(2, viewModel.PageCount);
        Assert.True(viewModel.CanNextPage);

        viewModel.NextPageCommand.Execute(null);

        Assert.Equal(5, viewModel.Entries.Count);
        Assert.Equal("Entry 21", viewModel.Entries[0].Title);

        viewModel.SearchText = "target phrase";

        Assert.Single(viewModel.Entries);
        Assert.Equal("Entry 25", viewModel.Entries[0].Title);
        Assert.Equal(1, viewModel.CurrentPage);
    }

    [Fact]
    public async Task UseSelectedLinkAsync_ForwardsSelectedLinkToCorrectRouter()
    {
        var magnet = new CatalogLink(
            new Uri("magnet:?xt=urn:btih:0123456789012345678901234567890123456789"),
            CatalogLinkKind.Magnet);
        var entry = new CatalogEntry("Entry", string.Empty, null, [magnet]);
        var source = new FakeCatalogSource([entry]);
        CatalogLink? routedLink = null;
        var viewModel = CreateViewModel([source], (link, _) =>
        {
            routedLink = link;
            return Task.CompletedTask;
        });
        viewModel.SourceUrl = "https://feeds.example.test/catalog.xml";
        await viewModel.LoadSourceCommand.ExecuteAsync(CancellationToken.None);
        viewModel.SelectedEntry = entry;

        await viewModel.UseSelectedLinkCommand.ExecuteAsync(CancellationToken.None);

        Assert.Same(magnet, routedLink);
        Assert.Contains("BitTorrent", viewModel.Status);
    }

    [Fact]
    public async Task UseSelectedLinkAsync_ForwardsHttpLinkToDownloadRouter()
    {
        var download = new CatalogLink(
            new Uri("https://cdn.example.test/game.zip"),
            CatalogLinkKind.HttpDownload);
        var entry = new CatalogEntry("Entry", string.Empty, null, [download]);
        CatalogLink? routedLink = null;
        var viewModel = CreateViewModel(
            [new FakeCatalogSource([entry])],
            (link, _) =>
            {
                routedLink = link;
                return Task.CompletedTask;
            });
        viewModel.SourceUrl = "https://feeds.example.test/catalog.xml";
        await viewModel.LoadSourceCommand.ExecuteAsync(CancellationToken.None);
        viewModel.SelectedEntry = entry;

        await viewModel.UseSelectedLinkCommand.ExecuteAsync(CancellationToken.None);

        Assert.Same(download, routedLink);
        Assert.Contains("HTTP", viewModel.Status);
    }

    [Fact]
    public async Task LoadSourceAsync_UsesSelectedSourceImplementation()
    {
        var rssEntry = new CatalogEntry("RSS result", string.Empty, null, []);
        var htmlEntry = new CatalogEntry("HTML result", string.Empty, null, []);
        var rssSource = new FakeCatalogSource([rssEntry]) { Name = "RSS / Atom" };
        var htmlSource = new FakeCatalogSource([htmlEntry]) { Name = "Page HTML" };
        var viewModel = CreateViewModel([rssSource, htmlSource], (_, _) => Task.CompletedTask);
        Assert.Same(rssSource, viewModel.SelectedSource);

        viewModel.SelectedSource = htmlSource;
        viewModel.SourceUrl = "https://catalog.example.test";
        await viewModel.LoadSourceCommand.ExecuteAsync(CancellationToken.None);

        Assert.Same(htmlEntry, Assert.Single(viewModel.Entries));
    }

    private static CatalogViewModel CreateViewModel(
        IEnumerable<ICatalogSource> sources,
        Func<CatalogLink, CancellationToken, Task> useLink) =>
        new(sources, NullLogger<CatalogViewModel>.Instance, useLink);

    private sealed class FakeCatalogSource(IReadOnlyList<CatalogEntry> entries) : ICatalogSource
    {
        public string Name { get; init; } = "Test";

        public Task<IReadOnlyList<CatalogEntry>> ReadAsync(
            Uri sourceUri,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(entries);
        }
    }
}

using System.IO;
using HyperFetch.Core.Downloads;
using HyperFetch.UI.ViewModels;

namespace HyperFetch.UI.Tests;

public sealed class DownloadPriorityQueueTests
{
    [Fact]
    public async Task DequeueAsync_PrefersHigherPriorityAndKeepsFifoForTies()
    {
        using var queue = new DownloadPriorityQueue();
        var firstNormal = CreateEntry("https://example.test/first");
        var secondNormal = CreateEntry("https://example.test/second");
        var high = CreateEntry("https://example.test/high");
        var low = CreateEntry("https://example.test/low");
        low.Priority = DownloadPriority.Basse;
        high.Priority = DownloadPriority.Haute;

        Assert.True(queue.TryEnqueue(firstNormal));
        Assert.True(queue.TryEnqueue(low));
        Assert.True(queue.TryEnqueue(secondNormal));
        Assert.True(queue.TryEnqueue(high));

        Assert.Same(high, await queue.DequeueAsync());
        Assert.Same(firstNormal, await queue.DequeueAsync());
        Assert.Same(secondNormal, await queue.DequeueAsync());
        Assert.Same(low, await queue.DequeueAsync());
    }

    [Fact]
    public async Task DequeueAsync_UsesPriorityChangesMadeWhileQueued()
    {
        using var queue = new DownloadPriorityQueue();
        var first = CreateEntry("https://example.test/first");
        var promoted = CreateEntry("https://example.test/promoted");

        queue.TryEnqueue(first);
        queue.TryEnqueue(promoted);
        promoted.Priority = DownloadPriority.Haute;

        Assert.Same(promoted, await queue.DequeueAsync());
        Assert.Same(first, await queue.DequeueAsync());
    }

    private static DownloadEntryViewModel CreateEntry(string source) =>
        new(new DownloadRequest(new Uri(source), Path.GetTempPath()));
}

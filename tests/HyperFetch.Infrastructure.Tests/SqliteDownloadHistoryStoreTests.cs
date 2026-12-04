using HyperFetch.Core.Downloads;
using HyperFetch.Infrastructure;

namespace HyperFetch.Infrastructure.Tests;

public sealed class SqliteDownloadHistoryStoreTests
{
    [Fact]
    public async Task SearchAsync_FindsSourceOrFilePath_AndSurvivesReopeningStore()
    {
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-History-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var databasePath = Path.Combine(root, "history.sqlite");
        var completedAt = DateTimeOffset.UtcNow;

        try
        {
            var store = new SqliteDownloadHistoryStore(databasePath);
            await store.AddAsync(new DownloadHistoryEntry(
                0,
                "https://example.test/archive.zip",
                Path.Combine(root, "archive.zip"),
                512,
                completedAt));
            await store.AddAsync(new DownloadHistoryEntry(
                0,
                "https://example.test/manual.pdf",
                Path.Combine(root, "manual.pdf"),
                128,
                completedAt.AddMinutes(1)));

            var reopenedStore = new SqliteDownloadHistoryStore(databasePath);
            var allEntries = await reopenedStore.SearchAsync();
            var searchResults = await reopenedStore.SearchAsync("ARCHIVE");

            Assert.Equal(2, allEntries.Count);
            Assert.Equal("manual.pdf", Path.GetFileName(allEntries[0].FilePath));
            var found = Assert.Single(searchResults);
            Assert.Equal("https://example.test/archive.zip", found.Source);
            Assert.Equal(completedAt, found.CompletedAt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddAsync_RejectsInvalidHistoryEntry()
    {
        var root = Path.Combine(Path.GetTempPath(), $"HyperFetch-History-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var store = new SqliteDownloadHistoryStore(Path.Combine(root, "history.sqlite"));

        try
        {
            await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(
                new DownloadHistoryEntry(0, "https://example.test/file", "file.bin", -1, DateTimeOffset.UtcNow)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

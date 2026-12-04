using HyperFetch.Core.Downloads;
using HyperFetch.Infrastructure;
using Microsoft.Data.Sqlite;

namespace HyperFetch.Infrastructure.Tests;

public sealed class SqliteDownloadHistoryStoreTests
{
    [Fact]
    public async Task HistorySurvivesStoreReopeningAndCanBeSearched()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"hyperfetch-history-{Guid.NewGuid():N}");
        try
        {
            var database = Path.Combine(directory, "history.db");
            var completedAt = DateTimeOffset.UtcNow;
            var first = new SqliteDownloadHistoryStore(database);
            await first.AddAsync(new DownloadHistoryEntry(
                "https://example.com/archive.zip",
                @"C:\Downloads\archive.zip",
                1234,
                completedAt));

            var reopened = new SqliteDownloadHistoryStore(database);
            var entries = await reopened.SearchAsync("archive");
            var entry = Assert.Single(entries);
            Assert.Equal("https://example.com/archive.zip", entry.Source);
            Assert.Equal(1234, entry.BytesDownloaded);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}

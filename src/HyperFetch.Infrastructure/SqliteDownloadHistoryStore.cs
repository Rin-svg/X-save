using Microsoft.Data.Sqlite;
using HyperFetch.Core.Downloads;

namespace HyperFetch.Infrastructure;

public sealed class SqliteDownloadHistoryStore : IDownloadHistoryStore
{
    private readonly string _databasePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteDownloadHistoryStore(string? databasePath = null)
    {
        _databasePath = databasePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HyperFetch",
            "history.db");
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
    }

    public async Task AddAsync(
        DownloadHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.Source);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.FilePath);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO download_history (source, file_path, bytes_downloaded, completed_at)
                VALUES ($source, $filePath, $bytes, $completed);
                """;
            command.Parameters.AddWithValue("$source", entry.Source);
            command.Parameters.AddWithValue("$filePath", entry.FilePath);
            command.Parameters.AddWithValue("$bytes", entry.BytesDownloaded);
            command.Parameters.AddWithValue("$completed", entry.CompletedAt.UtcTicks);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<DownloadHistoryEntry>> SearchAsync(
        string searchText,
        CancellationToken cancellationToken = default)
    {
        var term = searchText?.Trim() ?? string.Empty;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT source, file_path, bytes_downloaded, completed_at
                FROM download_history
                WHERE $term = '' OR source LIKE $pattern OR file_path LIKE $pattern
                ORDER BY completed_at DESC
                LIMIT 500;
                """;
            command.Parameters.AddWithValue("$term", term);
            command.Parameters.AddWithValue("$pattern", $"%{term}%");

            var entries = new List<DownloadHistoryEntry>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                entries.Add(new DownloadHistoryEntry(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt64(2),
                    new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero)));
            }
            return entries;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection($"Data Source={_databasePath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS download_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source TEXT NOT NULL,
                file_path TEXT NOT NULL,
                bytes_downloaded INTEGER NOT NULL,
                completed_at INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_download_history_completed
                ON download_history(completed_at DESC);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}

using System.Globalization;
using HyperFetch.Core.Downloads;
using Microsoft.Data.Sqlite;

namespace HyperFetch.Infrastructure;

public sealed class SqliteDownloadHistoryStore : IDownloadHistoryStore
{
    private readonly string _connectionString;

    public SqliteDownloadHistoryStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Le chemin de base de données doit inclure un dossier.", nameof(databasePath)));
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
        InitializeDatabase();
    }

    public async Task AddAsync(
        DownloadHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.Source) ||
            string.IsNullOrWhiteSpace(entry.FilePath) ||
            entry.BytesDownloaded < 0)
        {
            throw new ArgumentException("Les données d'historique sont invalides.", nameof(entry));
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO DownloadHistory (Source, FilePath, BytesDownloaded, CompletedAt)
            VALUES ($source, $filePath, $bytesDownloaded, $completedAt);
            """;
        command.Parameters.AddWithValue("$source", entry.Source);
        command.Parameters.AddWithValue("$filePath", entry.FilePath);
        command.Parameters.AddWithValue("$bytesDownloaded", entry.BytesDownloaded);
        command.Parameters.AddWithValue("$completedAt", entry.CompletedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DownloadHistoryEntry>> SearchAsync(
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var search = query?.Trim() ?? string.Empty;
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Source, FilePath, BytesDownloaded, CompletedAt
            FROM DownloadHistory
            WHERE $query = ''
               OR instr(lower(Source), lower($query)) > 0
               OR instr(lower(FilePath), lower($query)) > 0
            ORDER BY CompletedAt DESC, Id DESC;
            """;
        command.Parameters.AddWithValue("$query", search);

        var entries = new List<DownloadHistoryEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            entries.Add(new DownloadHistoryEntry(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                DateTimeOffset.Parse(
                    reader.GetString(4),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind)));
        }

        return entries;
    }

    private void InitializeDatabase()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA busy_timeout = 5000;
            CREATE TABLE IF NOT EXISTS DownloadHistory (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Source TEXT NOT NULL,
                FilePath TEXT NOT NULL,
                BytesDownloaded INTEGER NOT NULL CHECK (BytesDownloaded >= 0),
                CompletedAt TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_DownloadHistory_CompletedAt
                ON DownloadHistory (CompletedAt DESC, Id DESC);
            """;
        command.ExecuteNonQuery();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout = 5000;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

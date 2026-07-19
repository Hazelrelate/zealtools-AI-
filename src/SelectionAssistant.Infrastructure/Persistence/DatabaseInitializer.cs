using Microsoft.Data.Sqlite;

namespace SelectionAssistant.Infrastructure.Persistence;

public sealed class DatabaseInitializer(string databasePath)
{
    private const string SchemaSql = """
        PRAGMA journal_mode=WAL;
        PRAGMA foreign_keys=ON;
        CREATE TABLE IF NOT EXISTS sessions(
          id TEXT PRIMARY KEY,
          created_at TEXT NOT NULL,
          source_process TEXT NOT NULL,
          skill_name TEXT NOT NULL,
          provider_display_name TEXT NOT NULL,
          selection_text TEXT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS turns(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
          ordinal INTEGER NOT NULL,
          role INTEGER NOT NULL,
          content TEXT NOT NULL,
          UNIQUE(session_id, ordinal)
        );
        CREATE INDEX IF NOT EXISTS ix_sessions_created_at ON sessions(created_at DESC);
        """;

    private readonly string _databasePath = Path.GetFullPath(databasePath);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var connection = new SqliteConnection(BuildConnectionString(_databasePath));
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = SchemaSql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    internal static string BuildConnectionString(string databasePath) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
}

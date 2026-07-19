using System.Globalization;
using Microsoft.Data.Sqlite;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Storage;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SelectionAssistant.Infrastructure.Tests")]

namespace SelectionAssistant.Infrastructure.Persistence;

public sealed class SqliteHistoryRepository : IHistoryRepository, IDisposable
{
    private const string InsertSessionSql = """
        INSERT INTO sessions(
          id, created_at, source_process, skill_name, provider_display_name, selection_text)
        VALUES(
          $id, $createdAt, $sourceProcess, $skillName, $providerDisplayName, $selectionText);
        """;
    private const string InsertTurnSql = """
        INSERT INTO turns(session_id, ordinal, role, content)
        VALUES($sessionId, $ordinal, $role, $content);
        """;
    private const string EvictOldSessionsSql = """
        DELETE FROM sessions
        WHERE id IN (
          SELECT id FROM sessions ORDER BY created_at DESC, id DESC LIMIT -1 OFFSET 50
        );
        """;
    private readonly Func<CancellationToken, Task>? _afterSessionRead;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public SqliteHistoryRepository(string databasePath)
        : this(databasePath, null)
    {
    }

    internal SqliteHistoryRepository(
        string databasePath,
        Func<CancellationToken, Task>? afterSessionRead)
    {
        _connectionString = DatabaseInitializer.BuildConnectionString(databasePath);
        _afterSessionRead = afterSessionRead;
    }

    public async Task AddAsync(
        HistorySession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            using var transaction = connection.BeginTransaction();

            await using (var sessionCommand = connection.CreateCommand())
            {
                sessionCommand.Transaction = transaction;
                sessionCommand.CommandText = InsertSessionSql;
                sessionCommand.Parameters.AddWithValue("$id", session.Id.ToString("D"));
                sessionCommand.Parameters.AddWithValue(
                    "$createdAt",
                    session.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
                sessionCommand.Parameters.AddWithValue("$sourceProcess", session.SourceProcess);
                sessionCommand.Parameters.AddWithValue("$skillName", session.SkillName);
                sessionCommand.Parameters.AddWithValue(
                    "$providerDisplayName",
                    session.ProviderDisplayName);
                sessionCommand.Parameters.AddWithValue("$selectionText", session.SelectionText);
                await sessionCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            for (var ordinal = 0; ordinal < session.Turns.Count; ordinal++)
            {
                var turn = session.Turns[ordinal];
                await using var turnCommand = connection.CreateCommand();
                turnCommand.Transaction = transaction;
                turnCommand.CommandText = InsertTurnSql;
                turnCommand.Parameters.AddWithValue("$sessionId", session.Id.ToString("D"));
                turnCommand.Parameters.AddWithValue("$ordinal", ordinal);
                turnCommand.Parameters.AddWithValue("$role", (int)turn.Role);
                turnCommand.Parameters.AddWithValue("$content", turn.Content);
                await turnCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var evictionCommand = connection.CreateCommand())
            {
                evictionCommand.Transaction = transaction;
                evictionCommand.CommandText = EvictOldSessionsSql;
                await evictionCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            transaction.Commit();
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<IReadOnlyList<HistorySessionSummary>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
              id,
              created_at,
              source_process,
              skill_name,
              provider_display_name,
              substr(selection_text, 1, 80)
            FROM sessions
            WHERE selection_text LIKE $query ESCAPE '\'
               OR skill_name LIKE $query ESCAPE '\'
               OR source_process LIKE $query ESCAPE '\'
            ORDER BY created_at DESC
            LIMIT 50;
            """;
        command.Parameters.AddWithValue("$query", $"%{EscapeLikePattern(query)}%");

        var results = new List<HistorySessionSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new HistorySessionSummary(
                Guid.Parse(reader.GetString(0)),
                ParseTimestamp(reader.GetString(1)),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)));
        }

        return results;
    }

    public async Task<HistorySession?> GetAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
              sessions.id,
              sessions.created_at,
              sessions.source_process,
              sessions.skill_name,
              sessions.provider_display_name,
              sessions.selection_text,
              turns.role,
              turns.content
            FROM sessions
            LEFT JOIN turns ON turns.session_id = sessions.id
            WHERE sessions.id = $id
            ORDER BY turns.ordinal;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var storedId = Guid.Parse(reader.GetString(0));
        var createdAt = ParseTimestamp(reader.GetString(1));
        var sourceProcess = reader.GetString(2);
        var skillName = reader.GetString(3);
        var providerDisplayName = reader.GetString(4);
        var selectionText = reader.GetString(5);

        if (_afterSessionRead is not null)
        {
            await _afterSessionRead(cancellationToken);
        }

        var turns = new List<ConversationTurn>();
        do
        {
            if (!reader.IsDBNull(6))
            {
                turns.Add(new ConversationTurn((ChatRole)reader.GetInt32(6), reader.GetString(7)));
            }
        }
        while (await reader.ReadAsync(cancellationToken));

        return new HistorySession(
            storedId,
            createdAt,
            sourceProcess,
            skillName,
            providerDisplayName,
            selectionText,
            turns);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM sessions WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using (var deleteCommand = connection.CreateCommand())
            {
                deleteCommand.CommandText = "DELETE FROM sessions;";
                await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var checkpointCommand = connection.CreateCommand();
            checkpointCommand.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await checkpointCommand.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sessions;";
        return Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken),
            CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        _writeGate.Dispose();
    }

    private static string EscapeLikePattern(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}

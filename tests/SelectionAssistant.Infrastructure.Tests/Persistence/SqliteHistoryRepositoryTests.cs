using Microsoft.Data.Sqlite;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Persistence;

namespace SelectionAssistant.Infrastructure.Tests.Persistence;

[TestClass]
public sealed class SqliteHistoryRepositoryTests
{
    [TestMethod]
    public async Task AddFiftyFirstSession_DeletesOldestInSameOperation()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();

        for (var i = 1; i <= 51; i++)
        {
            await repository.AddAsync(HistoryFixtures.Session(i));
        }

        Assert.AreEqual(50, await repository.CountAsync());
        Assert.IsNull(await repository.GetAsync(HistoryFixtures.Id(1)));
        Assert.IsNotNull(await repository.GetAsync(HistoryFixtures.Id(51)));
    }

    [TestMethod]
    public async Task GetAsync_RoundTripsSessionAndOrderedTurns()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();
        var expected = HistoryFixtures.Session(7);

        await repository.AddAsync(expected);
        var actual = await repository.GetAsync(expected.Id);

        Assert.IsNotNull(actual);
        Assert.AreEqual(expected.Id, actual.Id);
        Assert.AreEqual(expected.CreatedAt, actual.CreatedAt);
        Assert.AreEqual(expected.SourceProcess, actual.SourceProcess);
        Assert.AreEqual(expected.SkillName, actual.SkillName);
        Assert.AreEqual(expected.ProviderDisplayName, actual.ProviderDisplayName);
        Assert.AreEqual(expected.SelectionText, actual.SelectionText);
        CollectionAssert.AreEqual(expected.Turns.ToArray(), actual.Turns.ToArray());
    }

    [TestMethod]
    public async Task GetAsync_WhenDeleteCommitsAfterSessionRead_ReturnsCompleteSnapshot()
    {
        using var database = new TemporaryDatabase();
        var sessionRead = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var resumeRead = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var readingRepository = await database.CreateRepositoryAsync(async cancellationToken =>
        {
            sessionRead.TrySetResult(true);
            await resumeRead.Task.WaitAsync(cancellationToken);
        });
        using var deletingRepository = await database.CreateRepositoryAsync();
        var expected = HistoryFixtures.Session(8);
        await readingRepository.AddAsync(expected);
        Assert.AreEqual("wal", await database.ReadJournalModeAsync());

        var getTask = readingRepository.GetAsync(expected.Id);
        await sessionRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        HistorySession? actual = null;
        try
        {
            await deletingRepository.DeleteAsync(expected.Id);
        }
        finally
        {
            resumeRead.TrySetResult(true);
            actual = await getTask;
        }

        Assert.IsNotNull(actual);
        CollectionAssert.AreEqual(expected.Turns.ToArray(), actual.Turns.ToArray());
    }

    [TestMethod]
    public async Task SearchAsync_MatchesSelectionSkillAndSourceProcess()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();
        var selectionMatch = HistoryFixtures.Session(1) with
        {
            SelectionText = "alpine-selection",
        };
        var skillMatch = HistoryFixtures.Session(2) with
        {
            SkillName = "alpine-skill",
        };
        var processMatch = HistoryFixtures.Session(3) with
        {
            SourceProcess = "alpine-process.exe",
        };

        await repository.AddAsync(selectionMatch);
        await repository.AddAsync(skillMatch);
        await repository.AddAsync(processMatch);

        var results = await repository.SearchAsync("alpine");

        CollectionAssert.AreEquivalent(
            new[] { selectionMatch.Id, skillMatch.Id, processMatch.Id },
            results.Select(result => result.Id).ToArray());
    }

    [TestMethod]
    public async Task SearchAsync_EscapesLikeWildcardsAndParameterizesApostrophe()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();
        var exactMatch = HistoryFixtures.Session(1) with
        {
            SelectionText = "prefix %_' suffix",
        };
        var wildcardDistractor = HistoryFixtures.Session(2) with
        {
            SelectionText = "ordinary text ending in apostrophe '",
        };

        await repository.AddAsync(exactMatch);
        await repository.AddAsync(wildcardDistractor);

        var results = await repository.SearchAsync("%_'");

        Assert.HasCount(1, results);
        Assert.AreEqual(exactMatch.Id, results[0].Id);
    }

    [TestMethod]
    public async Task DeleteAsync_CascadesToConversationTurns()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();
        var session = HistoryFixtures.Session(1);
        await repository.AddAsync(session);

        Assert.AreEqual(session.Turns.Count, await database.CountRowsAsync("turns"));

        await repository.DeleteAsync(session.Id);

        Assert.AreEqual(0, await database.CountRowsAsync("sessions"));
        Assert.AreEqual(0, await database.CountRowsAsync("turns"));
    }

    [TestMethod]
    public async Task ClearAsync_RemovesAllSessionAndTurnBodies()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();
        await repository.AddAsync(HistoryFixtures.Session(1));
        await repository.AddAsync(HistoryFixtures.Session(2));

        await repository.ClearAsync();

        Assert.AreEqual(0, await repository.CountAsync());
        Assert.AreEqual(0, await database.CountRowsAsync("sessions"));
        Assert.AreEqual(0, await database.CountRowsAsync("turns"));
    }

    [TestMethod]
    public async Task ConcurrentOrderedWriters_CompleteWithoutLocksAndStayWithinCapacity()
    {
        using var database = new TemporaryDatabase();
        using var repository = await database.CreateRepositoryAsync();

        var firstWriter = Task.Run(async () =>
        {
            for (var i = 1; i <= 30; i++)
            {
                await repository.AddAsync(HistoryFixtures.Session(i));
            }
        });
        var secondWriter = Task.Run(async () =>
        {
            for (var i = 31; i <= 60; i++)
            {
                await repository.AddAsync(HistoryFixtures.Session(i));
            }
        });

        await Task.WhenAll(firstWriter, secondWriter);

        Assert.AreEqual(50, await repository.CountAsync());
    }

    [TestMethod]
    public async Task SeparateRepositoryWriters_CompleteWithoutLocksAndStayWithinCapacity()
    {
        using var database = new TemporaryDatabase();
        using var firstRepository = await database.CreateRepositoryAsync();
        using var secondRepository = await database.CreateRepositoryAsync();

        var firstWriter = Task.Run(async () =>
        {
            for (var i = 61; i <= 90; i++)
            {
                await firstRepository.AddAsync(HistoryFixtures.Session(i));
            }
        });
        var secondWriter = Task.Run(async () =>
        {
            for (var i = 91; i <= 120; i++)
            {
                await secondRepository.AddAsync(HistoryFixtures.Session(i));
            }
        });

        await Task.WhenAll(firstWriter, secondWriter);

        Assert.AreEqual(50, await firstRepository.CountAsync());
    }

    private sealed class TemporaryDatabase : IDisposable
    {
        private readonly TemporaryFolder _folder = new();

        public TemporaryDatabase()
        {
            DatabasePath = Path.Combine(_folder.Path, "history.db");
        }

        public string DatabasePath { get; }

        public async Task<SqliteHistoryRepository> CreateRepositoryAsync(
            Func<CancellationToken, Task>? afterSessionRead = null)
        {
            var initializer = new DatabaseInitializer(DatabasePath);
            await initializer.InitializeAsync();
            return afterSessionRead is null
                ? new SqliteHistoryRepository(DatabasePath)
                : new SqliteHistoryRepository(DatabasePath, afterSessionRead);
        }

        public async Task<int> CountRowsAsync(string tableName)
        {
            if (tableName is not ("sessions" or "turns"))
            {
                throw new ArgumentOutOfRangeException(nameof(tableName));
            }

            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath,
                    Pooling = false,
                }.ToString());
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {tableName};";
            return Convert.ToInt32(
                await command.ExecuteScalarAsync(),
                System.Globalization.CultureInfo.InvariantCulture);
        }

        public async Task<string> ReadJournalModeAsync()
        {
            await using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath,
                    Pooling = false,
                }.ToString());
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode;";
            return Convert.ToString(
                await command.ExecuteScalarAsync(),
                System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }

        public void Dispose()
        {
            _folder.Dispose();
        }
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private static readonly string TestRoot = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SelectionAssistant.Tests"));
        private readonly string _path;

        public TemporaryFolder()
        {
            Directory.CreateDirectory(TestRoot);
            _path = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(TestRoot, Guid.NewGuid().ToString("N")));
            if (!string.Equals(
                    System.IO.Path.GetDirectoryName(_path),
                    TestRoot,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The temporary test directory is outside the test root.");
            }

            Directory.CreateDirectory(_path);
        }

        public string Path => _path;

        public void Dispose()
        {
            if (string.Equals(
                    System.IO.Path.GetDirectoryName(_path),
                    TestRoot,
                    StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(_path))
            {
                Directory.Delete(_path, true);
            }
        }
    }

    private sealed class HistoryFixtures
    {
        public static Guid Id(int value)
        {
            Span<byte> bytes = stackalloc byte[16];
            BitConverter.TryWriteBytes(bytes, value);
            bytes[6] = (byte)((bytes[6] & 0x0f) | 0x50);
            bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
            return new Guid(bytes);
        }

        public static HistorySession Session(int value) =>
            new(
                Id(value),
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(value),
                $"process-{value}.exe",
                $"skill-{value}",
                $"provider-{value}",
                $"selection-{value}",
                [
                    new ConversationTurn(ChatRole.User, $"question-{value}"),
                    new ConversationTurn(ChatRole.Assistant, $"answer-{value}"),
                ]);
    }
}

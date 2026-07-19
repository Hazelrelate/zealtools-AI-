using System.Reflection;
using System.Text.Json;
using SelectionAssistant.Infrastructure.Diagnostics;

namespace SelectionAssistant.Infrastructure.Tests.Diagnostics;

[TestClass]
public sealed class PrivacySafeFileLoggerTests
{
    private static readonly string[] AllowlistedFieldNames =
    [
        "ErrorType",
        "Module",
        "ProviderDisplayName",
        "StatusCode",
        "Timestamp",
    ];

    [TestMethod]
    public void DiagnosticEvent_ExposesOnlyFiveAllowlistedFields()
    {
        var properties = typeof(DiagnosticEvent)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property => property.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        CollectionAssert.AreEqual(AllowlistedFieldNames, properties);
        Assert.IsFalse(typeof(PrivacySafeFileLogger)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .SelectMany(method => method.GetParameters())
            .Any(parameter => typeof(Exception).IsAssignableFrom(parameter.ParameterType)));
    }

    [TestMethod]
    public async Task WriteAsync_WritesOnlyAllowlistedFieldsAndNoSensitiveBody()
    {
        using var folder = new TemporaryFolder();
        using var logger = new PrivacySafeFileLogger(folder.Path, maxBytes: 1024, retentionDays: 7);
        const string selection = "selection-fixture-private";
        const string prompt = "prompt-fixture-private";
        const string content = "content-fixture-private";
        const string secret = "sk-fixture-private";

        await logger.WriteAsync(new DiagnosticEvent(
            DateTimeOffset.Parse("2026-07-18T20:00:00+08:00", null),
            "ProviderHub",
            "OpenAI 主力",
            "RateLimited",
            429));

        var files = Directory.GetFiles(folder.Path, "app-*.log");
        Assert.HasCount(1, files);
        var file = files[0];
        var text = await File.ReadAllTextAsync(file);
        using var document = JsonDocument.Parse(text);
        var names = document.RootElement
            .EnumerateObject()
            .Select(property => property.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(AllowlistedFieldNames, names);
        StringAssert.Contains(text, "RateLimited");
        Assert.IsFalse(text.Contains(selection, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(prompt, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(content, StringComparison.Ordinal));
        Assert.IsFalse(text.Contains(secret, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Rotation_UsesUtf8ByteCountAndRestartsIndexEachDay()
    {
        using var folder = new TemporaryFolder();
        var clock = new FakeTimeProvider(
            new DateTimeOffset(2026, 7, 18, 12, 0, 0, TimeSpan.Zero));
        using var logger = new PrivacySafeFileLogger(
            folder.Path,
            maxBytes: 300,
            retentionDays: 7,
            clock);

        for (var index = 0; index < 20; index++)
        {
            await logger.WriteAsync(LogFixture.Event(
                clock.GetUtcNow(),
                $"Error{index:D2}",
                new string('界', 20)));
        }

        var firstDayFiles = Directory.GetFiles(folder.Path, "app-20260718-*.log");
        Assert.IsGreaterThan(1, firstDayFiles.Length);
        Assert.IsTrue(firstDayFiles.All(path => new FileInfo(path).Length <= 300));

        clock.Advance(TimeSpan.FromDays(1));
        await logger.WriteAsync(LogFixture.Event(clock.GetUtcNow(), "NextDay", "模型"));

        Assert.IsTrue(File.Exists(Path.Combine(folder.Path, "app-20260719-0.log")));
        Assert.IsTrue(Directory.GetFiles(folder.Path, "app-*.log")
            .All(path => new FileInfo(path).Length <= 300));
    }

    [TestMethod]
    public async Task StartupAndFirstWriteOfNewDay_PruneOnlyExpiredLogFiles()
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "app-20260710-0.log"), "old");
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "app-20260711-0.log"), "boundary");
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "do-not-delete.log"), "unrelated");
        var clock = new FakeTimeProvider(
            new DateTimeOffset(2026, 7, 18, 12, 0, 0, TimeSpan.Zero));

        using var logger = new PrivacySafeFileLogger(
            folder.Path,
            maxBytes: 1024,
            retentionDays: 7,
            clock);

        Assert.IsFalse(File.Exists(Path.Combine(folder.Path, "app-20260710-0.log")));
        Assert.IsTrue(File.Exists(Path.Combine(folder.Path, "app-20260711-0.log")));
        await logger.WriteAsync(LogFixture.Event(clock.GetUtcNow(), "Today"));

        clock.Advance(TimeSpan.FromDays(8));
        await logger.WriteAsync(LogFixture.Event(clock.GetUtcNow(), "AfterEightDays"));

        Assert.IsFalse(File.Exists(Path.Combine(folder.Path, "app-20260711-0.log")));
        Assert.IsEmpty(Directory.GetFiles(folder.Path, "app-20260718-*.log"));
        Assert.IsTrue(File.Exists(Path.Combine(folder.Path, "app-20260726-0.log")));
        Assert.IsTrue(File.Exists(Path.Combine(folder.Path, "do-not-delete.log")));
    }

    [TestMethod]
    public async Task ConcurrentWrites_AreCompleteValidAndWithinFileLimit()
    {
        using var folder = new TemporaryFolder();
        var clock = new FakeTimeProvider(
            new DateTimeOffset(2026, 7, 18, 12, 0, 0, TimeSpan.Zero));
        using var logger = new PrivacySafeFileLogger(
            folder.Path,
            maxBytes: 1024,
            retentionDays: 7,
            clock);

        await Task.WhenAll(Enumerable.Range(0, 200).Select(index =>
            logger.WriteAsync(LogFixture.Event(clock.GetUtcNow(), $"Concurrent{index:D3}"))));

        var files = Directory.GetFiles(folder.Path, "app-*.log");
        Assert.IsTrue(files.All(path => new FileInfo(path).Length <= 1024));
        var errorTypes = new List<string>();
        foreach (var line in files.SelectMany(File.ReadAllLines))
        {
            using var document = JsonDocument.Parse(line);
            errorTypes.Add(document.RootElement.GetProperty("ErrorType").GetString() ?? string.Empty);
        }

        Assert.HasCount(200, errorTypes);
        Assert.AreEqual(200, errorTypes.Distinct(StringComparer.Ordinal).Count());
    }

    private sealed class LogFixture
    {
        public static DiagnosticEvent Event(
            DateTimeOffset timestamp,
            string errorType,
            string providerDisplayName = "Provider") =>
            new(timestamp, "ProviderHub", providerDisplayName, errorType, 429);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset utcNow)
        {
            _utcNow = utcNow.ToUniversalTime();
        }

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan amount)
        {
            _utcNow += amount;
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
                throw new InvalidOperationException("The temporary directory is outside the test root.");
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
}

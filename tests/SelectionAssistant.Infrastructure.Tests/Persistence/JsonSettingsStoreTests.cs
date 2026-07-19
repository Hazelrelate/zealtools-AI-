using SelectionAssistant.Infrastructure.Persistence;

namespace SelectionAssistant.Infrastructure.Tests.Persistence;

[TestClass]
public sealed class JsonSettingsStoreTests
{
    [TestMethod]
    public async Task MissingFile_LoadsDefaults_AndSaveNeverContainsSecret()
    {
        using var folder = new TemporaryFolder();
        var store = new JsonSettingsStore(folder.Path);

        var settings = await store.LoadAsync();

        Assert.AreEqual("Ctrl+Alt+Q", settings.HotKey);

        await store.SaveAsync(settings);
        var json = await File.ReadAllTextAsync(Path.Combine(folder.Path, "settings.json"));
        Assert.IsFalse(json.Contains("apiKey", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(json.Contains("secret", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public async Task CorruptFile_IsMovedAside_AndDefaultsAreReturned()
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "settings.json"), "{");
        var store = new JsonSettingsStore(folder.Path);

        var settings = await store.LoadAsync();

        Assert.AreEqual(1, settings.SchemaVersion);
        Assert.HasCount(1, Directory.GetFiles(folder.Path, "settings.corrupt-*.json"));
        Assert.IsFalse(File.Exists(Path.Combine(folder.Path, "settings.json")));
    }
}

internal sealed class TemporaryFolder : IDisposable
{
    public TemporaryFolder()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"SelectionAssistant.Tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, true);
        }
    }
}

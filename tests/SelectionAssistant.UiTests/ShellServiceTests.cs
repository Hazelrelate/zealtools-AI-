using SelectionAssistant.App.Shell;

namespace SelectionAssistant.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class ShellServiceTests
{
    [TestMethod]
    public async Task SecondaryInstance_SendsOnlyKnownCommandToPrimary()
    {
        var identity = $"test-{Guid.NewGuid():N}";
        await using var primary = new SingleInstanceService(identity);
        await using var secondary = new SingleInstanceService(identity);
        var received = new TaskCompletionSource<SingleInstanceCommand>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        primary.CommandReceived += (_, command) => received.TrySetResult(command);

        Assert.IsTrue(primary.IsPrimary);
        Assert.IsFalse(secondary.IsPrimary);
        StringAssert.StartsWith(primary.MutexName, @"Local\SelectionAssistant-");

        primary.StartListening();
        await secondary.SendAsync(SingleInstanceCommand.ShowSettings);

        var command = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(SingleInstanceCommand.ShowSettings, command);
    }

    [TestMethod]
    public void StartupRegistration_WritesQuotedAbsolutePathAndDeletesOnlyItsValue()
    {
        var registry = new RecordingStartupRegistry();
        var executable = Path.Combine(
            Path.GetPathRoot(Environment.SystemDirectory)!,
            "Apps",
            "SelectionAssistant.exe");
        var service = new StartupRegistrationService(executable, registry);

        service.SetEnabled(true);

        Assert.AreEqual("SelectionAssistant", registry.LastWrittenName);
        Assert.AreEqual($"\"{Path.GetFullPath(executable)}\"", registry.Value);
        Assert.IsTrue(service.IsEnabled);

        service.SetEnabled(false);

        Assert.AreEqual("SelectionAssistant", registry.LastDeletedName);
        Assert.IsFalse(service.IsEnabled);
    }

    private sealed class RecordingStartupRegistry : IStartupRegistry
    {
        public string? Value { get; private set; }

        public string? LastWrittenName { get; private set; }

        public string? LastDeletedName { get; private set; }

        public string? Read(string valueName) => Value;

        public void Write(string valueName, string value)
        {
            LastWrittenName = valueName;
            Value = value;
        }

        public void Delete(string valueName)
        {
            LastDeletedName = valueName;
            Value = null;
        }
    }
}

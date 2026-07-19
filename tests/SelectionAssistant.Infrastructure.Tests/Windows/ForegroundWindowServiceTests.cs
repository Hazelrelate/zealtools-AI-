using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Windows;

namespace SelectionAssistant.Infrastructure.Tests.Windows;

[TestClass]
public sealed class ForegroundWindowServiceTests
{
    private static readonly NativeWindowHandle Source = new((nint)42);
    internal const uint SourceProcessId = 100;
    internal const uint SourceThreadId = 200;

    [TestMethod]
    public void GetForegroundWindowSnapshot_WhenNoForegroundWindow_ReturnsNull()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = 0 };
        var service = CreateService(native);

        Assert.IsNull(service.GetForegroundWindowSnapshot());
    }

    [TestMethod]
    public void GetForegroundWindowSnapshot_WhenProcessCannotBeInspected_ReturnsNull()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = Source.Value };
        var inspector = new FakeProcessInspector { ProcessName = null };
        var service = CreateService(native, inspector);

        Assert.IsNull(service.GetForegroundWindowSnapshot());
    }

    [TestMethod]
    public void GetCursorPosition_WhenNativeQueryFails_ReturnsNull()
    {
        var native = new FakeWindowNativeApi { CursorQuerySucceeds = false };
        var service = CreateService(native);

        Assert.IsNull(service.GetCursorPosition());
    }

    [TestMethod]
    public void GetForegroundWindowSnapshot_WhenQueriesSucceed_ReturnsIdentity()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = Source.Value };
        var inspector = new FakeProcessInspector { ProcessName = "WINWORD" };
        var service = CreateService(native, inspector);

        var snapshot = service.GetForegroundWindowSnapshot();

        Assert.IsNotNull(snapshot);
        Assert.AreEqual(Source, snapshot.Window);
        Assert.AreEqual("WINWORD", snapshot.ProcessName);
        Assert.AreEqual(SourceProcessId, snapshot.ProcessId);
        Assert.AreEqual(SourceThreadId, snapshot.ThreadId);
        Assert.AreEqual(SourceProcessId, inspector.LastProcessId);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenSourceClosed_ReturnsSourceClosedWithoutActivation()
    {
        var native = new FakeWindowNativeApi { WindowExists = false };
        var service = CreateService(native);

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.SourceClosed, status);
        Assert.AreEqual(0, native.ShowWindowCalls);
        Assert.AreEqual(0, native.SetForegroundWindowCalls);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenSourceHasHigherIntegrity_ReturnsInputBlocked()
    {
        var native = new FakeWindowNativeApi();
        var inspector = new FakeProcessInspector
        {
            IntegrityComparison = ProcessIntegrityComparison.Higher
        };
        var service = CreateService(native, inspector);

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.InputBlocked, status);
        Assert.AreEqual(SourceProcessId, inspector.LastProcessId);
        Assert.AreEqual(0, native.ShowWindowCalls);
        Assert.AreEqual(0, native.SetForegroundWindowCalls);
    }

    [TestMethod]
    public async Task TryActivateAsync_PollsEveryFiftyMillisecondsUntilWindowIsForeground()
    {
        var native = new FakeWindowNativeApi
        {
            ForegroundSequence = new Queue<nint>([(nint)7, Source.Value])
        };
        var time = new ImmediateTimeProvider();
        var service = CreateService(native, timeProvider: time);

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.Activated, status);
        Assert.AreEqual(0, native.ShowWindowCalls);
        Assert.AreEqual(1, native.SetForegroundWindowCalls);
        CollectionAssert.AreEqual(
            new[] { TimeSpan.FromMilliseconds(50) },
            time.Delays);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenSourceIsAlreadyForeground_DoesNotChangeWindowState()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = Source.Value };
        var time = new ImmediateTimeProvider();
        var service = CreateService(native, timeProvider: time);

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.Activated, status);
        Assert.AreEqual(0, native.ShowWindowCalls);
        Assert.AreEqual(0, native.SetForegroundWindowCalls);
        Assert.HasCount(0, time.Delays);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenSourceIsMinimized_RestoresBeforeActivation()
    {
        var native = new FakeWindowNativeApi
        {
            ForegroundSequence = new Queue<nint>([(nint)7, Source.Value]),
            IsMinimized = true,
        };
        var service = CreateService(native, timeProvider: new ImmediateTimeProvider());

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.Activated, status);
        Assert.AreEqual(1, native.ShowWindowCalls);
        Assert.AreEqual(9, native.LastShowCommand);
        Assert.AreEqual(1, native.SetForegroundWindowCalls);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenWindowNeverBecomesForeground_TimesOutAfterFiveHundredMilliseconds()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = (nint)7 };
        var time = new ImmediateTimeProvider();
        var service = CreateService(native, timeProvider: time);

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.ActivationFailed, status);
        Assert.HasCount(10, time.Delays);
        Assert.AreEqual(TimeSpan.FromMilliseconds(500), time.Delays.Aggregate(TimeSpan.Zero, (sum, delay) => sum + delay));
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenWindowClosesWhilePolling_ReturnsSourceClosed()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = (nint)7 };
        native.IsWindowResults.Enqueue(true);
        native.IsWindowResults.Enqueue(true);
        native.IsWindowResults.Enqueue(false);
        var service = CreateService(native, timeProvider: new ImmediateTimeProvider());

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.SourceClosed, status);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenCancelled_PropagatesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var native = new FakeWindowNativeApi { ForegroundWindow = (nint)7 };
        native.OnSetForegroundWindow = cancellation.Cancel;
        var service = CreateService(native, timeProvider: new ImmediateTimeProvider());

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => service.TryActivateAsync(Source, SourceProcessId, SourceThreadId, cancellation.Token));
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenProcessChangedBeforeActivation_ReturnsSourceClosed()
    {
        var native = new FakeWindowNativeApi { ProcessId = SourceProcessId + 1 };
        var service = CreateService(native);

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.SourceClosed, status);
        Assert.AreEqual(0, native.ShowWindowCalls);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task TryActivateAsync_WhenProcessOrThreadChangesDuringPolling_ReturnsSourceClosed(
        bool changeProcess,
        bool changeThread)
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = (nint)7 };
        native.Identities.Enqueue((SourceProcessId, SourceThreadId));
        native.Identities.Enqueue((SourceProcessId, SourceThreadId));
        native.Identities.Enqueue((
            changeProcess ? SourceProcessId + 1 : SourceProcessId,
            changeThread ? SourceThreadId + 1 : SourceThreadId));
        var service = CreateService(native, timeProvider: new ImmediateTimeProvider());

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.SourceClosed, status);
    }

    [TestMethod]
    public async Task TryActivateAsync_WhenSameHandleBecomesForegroundWithNewIdentity_DoesNotActivate()
    {
        var native = new FakeWindowNativeApi { ForegroundWindow = Source.Value };
        native.Identities.Enqueue((SourceProcessId, SourceThreadId));
        native.Identities.Enqueue((SourceProcessId, SourceThreadId));
        native.Identities.Enqueue((SourceProcessId + 1, SourceThreadId + 1));
        var service = CreateService(native, timeProvider: new ImmediateTimeProvider());

        var status = await ActivateAsync(service);

        Assert.AreEqual(WindowActivationStatus.SourceClosed, status);
    }

    private static ForegroundWindowService CreateService(
        FakeWindowNativeApi native,
        FakeProcessInspector? inspector = null,
        TimeProvider? timeProvider = null) =>
        new(native, inspector ?? new FakeProcessInspector(), timeProvider ?? TimeProvider.System);

    private static Task<WindowActivationStatus> ActivateAsync(ForegroundWindowService service) =>
        service.TryActivateAsync(Source, SourceProcessId, SourceThreadId, CancellationToken.None);
}

internal sealed class FakeWindowNativeApi : IWindowNativeApi
{
    public nint ForegroundWindow { get; set; } = (nint)7;
    public Queue<nint>? ForegroundSequence { get; set; }
    public bool CursorQuerySucceeds { get; set; } = true;
    public NativePoint Cursor { get; set; } = new(10, 20);
    public bool WindowExists { get; set; } = true;
    public bool IsMinimized { get; set; }
    public Queue<bool> IsWindowResults { get; } = new();
    public int ShowWindowCalls { get; private set; }
    public int? LastShowCommand { get; private set; }
    public int SetForegroundWindowCalls { get; private set; }
    public Action? OnSetForegroundWindow { get; set; }
    public uint ProcessId { get; set; } = ForegroundWindowServiceTests.SourceProcessId;
    public uint ThreadId { get; set; } = ForegroundWindowServiceTests.SourceThreadId;
    public Queue<(uint ProcessId, uint ThreadId)> Identities { get; } = new();

    public nint GetForegroundWindow() =>
        ForegroundSequence is { Count: > 0 } ? ForegroundSequence.Dequeue() : ForegroundWindow;

    public bool GetCursorPos(out NativePoint point)
    {
        point = Cursor;
        return CursorQuerySucceeds;
    }

    public bool IsWindow(nint window) =>
        IsWindowResults.Count > 0 ? IsWindowResults.Dequeue() : WindowExists;

    public bool IsIconic(nint window) => IsMinimized;

    public uint GetWindowThreadProcessId(nint window, out uint processId)
    {
        var identity = Identities.Count > 0 ? Identities.Dequeue() : (ProcessId, ThreadId);
        processId = identity.ProcessId;
        return identity.ThreadId;
    }

    public bool ShowWindow(nint window, int command)
    {
        ShowWindowCalls++;
        LastShowCommand = command;
        return true;
    }

    public bool SetForegroundWindow(nint window)
    {
        SetForegroundWindowCalls++;
        OnSetForegroundWindow?.Invoke();
        return true;
    }
}

internal sealed class FakeProcessInspector : IProcessInspector
{
    public string? ProcessName { get; set; } = "notepad";
    public ProcessIntegrityComparison IntegrityComparison { get; set; } = ProcessIntegrityComparison.NotHigher;
    public uint? LastProcessId { get; private set; }
    public string? GetProcessName(uint processId)
    {
        LastProcessId = processId;
        return ProcessName;
    }
    public ProcessIntegrityComparison CompareIntegrity(uint processId)
    {
        LastProcessId = processId;
        return IntegrityComparison;
    }
}

internal sealed class ImmediateTimeProvider : TimeProvider
{
    public List<TimeSpan> Delays { get; } = [];

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Delays.Add(dueTime);
        return new ImmediateTimer(callback, state);
    }

    private sealed class ImmediateTimer : ITimer
    {
        private bool _disposed;

        public ImmediateTimer(TimerCallback callback, object? state) =>
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (!_disposed)
                {
                    callback(state);
                }
            });

        public bool Change(TimeSpan dueTime, TimeSpan period) => false;
        public void Dispose() => _disposed = true;
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

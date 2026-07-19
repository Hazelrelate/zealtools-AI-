using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Native;
using SelectionAssistant.Infrastructure.Selection;

namespace SelectionAssistant.Infrastructure.Tests.Selection;

[TestClass]
public sealed class SelectionCaptureServiceTests
{
    private static readonly string[] ExpectedCaptureOrder = ["activate", "snapshot", "set", "copy", "read", "restore"];
    private static readonly TriggerContext Trigger = new(
        new NativeWindowHandle((nint)42), "source", 100, 200, new ScreenPoint(10, 20), TriggerCause.HotKey);

    [TestMethod]
    public async Task Capture_FirstRetryReturnsSelectionAndRestoresClipboard()
    {
        var clipboard = new FakeClipboard("original", ["selected"]);
        var delay = new FakeCaptureDelay();
        var service = CreateService(clipboard, delay: delay);

        var result = await service.CaptureAsync(Trigger, CancellationToken.None);

        Assert.AreEqual(SelectionCaptureStatus.Success, result.Status);
        Assert.AreEqual("selected", result.Selection!.Text);
        Assert.AreEqual(100u, result.Selection.SourceProcessId);
        Assert.AreEqual(200u, result.Selection.SourceThreadId);
        Assert.AreEqual("original", clipboard.Text);
        CollectionAssert.AreEqual(new[] { TimeSpan.FromMilliseconds(80) }, delay.Delays);
    }

    [TestMethod]
    public async Task Capture_DirectSelectionSkipsClipboardAndKeyboard()
    {
        var clipboard = new FakeClipboard("original", []);
        var keyboard = new FakeKeyboard();
        var direct = new FakeTextSelectionReader(
            DirectSelectionReadResult.Selected("direct selection"));

        var result = await CreateService(
            clipboard,
            keyboard,
            directSelection: direct).CaptureAsync(Trigger, CancellationToken.None);

        Assert.AreEqual(SelectionCaptureStatus.Success, result.Status);
        Assert.AreEqual("direct selection", result.Selection!.Text);
        Assert.AreEqual(0, clipboard.CaptureCalls);
        Assert.AreEqual(0, keyboard.CopyCalls);
    }

    [TestMethod]
    public async Task Capture_DirectSupportedEmptySkipsClipboardFallback()
    {
        var clipboard = new FakeClipboard("original", ["must not be read"]);
        var direct = new FakeTextSelectionReader(DirectSelectionReadResult.Empty());

        var result = await CreateService(
            clipboard,
            directSelection: direct).CaptureAsync(Trigger, CancellationToken.None);

        Assert.AreEqual(SelectionCaptureStatus.Empty, result.Status);
        Assert.AreEqual(0, clipboard.CaptureCalls);
        Assert.AreEqual(0, clipboard.ReadCount);
    }

    [TestMethod]
    public async Task Capture_ThirdRetryReturnsSelectionAndNeverReadsFourthTime()
    {
        var clipboard = new FakeClipboard("original", [null, null, "third", "fourth"]);
        var delay = new FakeCaptureDelay();

        var result = await CreateService(clipboard, delay: delay).CaptureAsync(Trigger, CancellationToken.None);

        Assert.AreEqual("third", result.Selection!.Text);
        Assert.AreEqual(3, clipboard.ReadCount);
        Assert.HasCount(3, delay.Delays);
    }

    [TestMethod]
    public async Task Capture_RestoreFailureOverridesCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var clipboard = new FakeClipboard("original", [null]) { RestoreThrows = true };
        var delay = new FakeCaptureDelay { OnDelay = cancellation.Cancel };

        var result = await CreateService(clipboard, delay: delay).CaptureAsync(Trigger, cancellation.Token);

        Assert.AreEqual(SelectionCaptureStatus.Failed, result.Status);
        Assert.AreEqual(SelectionCaptureFailure.ClipboardRestoreFailed, result.Failure);
    }

    [TestMethod]
    public async Task Capture_ThreeSentinelsReturnEmptyWithNoFourthRead()
    {
        var clipboard = new FakeClipboard("original", [null, null, null, "never"]);
        var delay = new FakeCaptureDelay();

        var result = await CreateService(clipboard, delay: delay).CaptureAsync(Trigger, CancellationToken.None);

        Assert.AreEqual(SelectionCaptureStatus.Empty, result.Status);
        Assert.AreEqual(3, clipboard.ReadCount);
        CollectionAssert.AreEqual(
            new[] { TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(240), TimeSpan.FromMilliseconds(600) },
            delay.Delays);
        Assert.AreEqual("original", clipboard.Text);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   \r\n")]
    public async Task Capture_NullOrWhitespaceReturnsEmpty(string copiedText)
    {
        string? value = copiedText.Length == 0 ? null : copiedText;
        var result = await CreateService(new FakeClipboard("original", [value])).CaptureAsync(Trigger, CancellationToken.None);
        Assert.AreEqual(SelectionCaptureStatus.Empty, result.Status);
        Assert.AreEqual(0, result.CharacterCount);
    }

    [TestMethod]
    public async Task Capture_ExactlyMaximumLengthSucceeds()
    {
        var text = new string('a', SelectionContext.MaxCharacters);
        var result = await CreateService(new FakeClipboard("original", [text])).CaptureAsync(Trigger, CancellationToken.None);
        Assert.AreEqual(SelectionCaptureStatus.Success, result.Status);
        Assert.AreEqual(SelectionContext.MaxCharacters, result.CharacterCount);
        Assert.AreSame(text, result.Selection!.Text);
    }

    [TestMethod]
    public async Task Capture_OneOverMaximumIsOversizedWithoutSelectionBody()
    {
        var text = new string('a', SelectionContext.MaxCharacters + 1);
        var result = await CreateService(new FakeClipboard("original", [text])).CaptureAsync(Trigger, CancellationToken.None);
        Assert.AreEqual(SelectionCaptureStatus.Oversized, result.Status);
        Assert.AreEqual(SelectionContext.MaxCharacters + 1, result.CharacterCount);
        Assert.IsNull(result.Selection);
    }

    [TestMethod]
    public async Task Capture_CancellationAfterSnapshotRestoresThenRethrows()
    {
        using var cancellation = new CancellationTokenSource();
        var clipboard = new FakeClipboard("original", [null]);
        var delay = new FakeCaptureDelay { OnDelay = cancellation.Cancel };

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => CreateService(clipboard, delay: delay).CaptureAsync(Trigger, cancellation.Token));

        Assert.AreEqual("original", clipboard.Text);
        Assert.AreEqual(1, clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task Capture_InputFailureReturnsInputBlockedAndRestores()
    {
        var clipboard = new FakeClipboard("original", []);
        var keyboard = new FakeKeyboard { ThrowOnCopy = true };
        var result = await CreateService(clipboard, keyboard).CaptureAsync(Trigger, CancellationToken.None);
        AssertFailure(result, SelectionCaptureFailure.InputBlocked);
        Assert.AreEqual("original", clipboard.Text);
    }

    [TestMethod]
    public async Task Capture_RestoreFailureOverridesInputFailure()
    {
        var clipboard = new FakeClipboard("original", []) { RestoreThrows = true };
        var keyboard = new FakeKeyboard { ThrowOnCopy = true };
        var result = await CreateService(clipboard, keyboard).CaptureAsync(Trigger, CancellationToken.None);
        AssertFailure(result, SelectionCaptureFailure.ClipboardRestoreFailed);
    }

    [TestMethod]
    [DataRow("capture")]
    [DataRow("set")]
    [DataRow("read")]
    public async Task Capture_ClipboardFailuresReturnUnavailableAndRestoreWhenSnapshotExists(string failurePoint)
    {
        var clipboard = new FakeClipboard("original", ["selected"])
        {
            CaptureThrows = failurePoint == "capture",
            SetThrows = failurePoint == "set",
            ReadThrows = failurePoint == "read"
        };

        var keyboard = new FakeKeyboard();
        var result = await CreateService(clipboard, keyboard).CaptureAsync(Trigger, CancellationToken.None);

        AssertFailure(result, SelectionCaptureFailure.ClipboardUnavailable);
        Assert.AreEqual(failurePoint == "capture" ? 0 : 1, clipboard.RestoreCalls);
        if (failurePoint == "capture")
        {
            Assert.AreEqual(0, clipboard.SetCalls);
            Assert.AreEqual(0, keyboard.CopyCalls);
        }
    }

    [TestMethod]
    public async Task Capture_RestoreFailureOverridesClipboardReadFailure()
    {
        var clipboard = new FakeClipboard("original", ["selected"]) { ReadThrows = true, RestoreThrows = true };
        var result = await CreateService(clipboard).CaptureAsync(Trigger, CancellationToken.None);
        AssertFailure(result, SelectionCaptureFailure.ClipboardRestoreFailed);
    }

    [TestMethod]
    [DataRow(WindowActivationStatus.SourceClosed, SelectionCaptureFailure.SourceClosed)]
    [DataRow(WindowActivationStatus.ActivationFailed, SelectionCaptureFailure.ActivationFailed)]
    [DataRow(WindowActivationStatus.InputBlocked, SelectionCaptureFailure.InputBlocked)]
    public async Task Capture_ActivationFailureNeverTouchesClipboard(
        WindowActivationStatus activation,
        SelectionCaptureFailure expected)
    {
        var clipboard = new FakeClipboard("original", []);
        var foreground = new FakeForeground { Status = activation };

        var result = await CreateService(clipboard, foreground: foreground).CaptureAsync(Trigger, CancellationToken.None);

        AssertFailure(result, expected);
        Assert.AreEqual(0, clipboard.CaptureCalls);
        Assert.AreEqual(Trigger.ProcessId, foreground.PassedProcessId);
        Assert.AreEqual(Trigger.ThreadId, foreground.PassedThreadId);
    }

    [TestMethod]
    public async Task Capture_PerformsIdentityActivationSnapshotSentinelAndCopyInOrder()
    {
        var events = new List<string>();
        var clipboard = new FakeClipboard("original", ["selected"]) { Events = events };
        var keyboard = new FakeKeyboard { Events = events };
        var foreground = new FakeForeground { Events = events };

        await CreateService(clipboard, keyboard, foreground).CaptureAsync(Trigger, CancellationToken.None);

        CollectionAssert.AreEqual(ExpectedCaptureOrder, events);
    }

    [TestMethod]
    public void SendInputKeyboard_PartialCopyReleasesControlAndThrows()
    {
        var native = new FakeInputNativeApi([2, 1]);
        var keyboard = new SendInputKeyboard(native);

        Assert.ThrowsExactly<InputInjectionException>(keyboard.SendCopy);

        Assert.HasCount(2, native.Batches);
        Assert.HasCount(4, native.Batches[0]);
        Assert.AreEqual((ushort)0x11, native.Batches[0][0].Data.Keyboard.VirtualKey);
        Assert.AreEqual((ushort)0x43, native.Batches[0][1].Data.Keyboard.VirtualKey);
        Assert.AreEqual(0u, native.Batches[0][1].Data.Keyboard.Flags);
        Assert.AreEqual(2u, native.Batches[0][2].Data.Keyboard.Flags);
        Assert.HasCount(2, native.Batches[1]);
        Assert.AreEqual((ushort)0x43, native.Batches[1][0].Data.Keyboard.VirtualKey);
        Assert.AreEqual(2u, native.Batches[1][0].Data.Keyboard.Flags);
        Assert.AreEqual((ushort)0x11, native.Batches[1][1].Data.Keyboard.VirtualKey);
        Assert.AreEqual(2u, native.Batches[1][1].Data.Keyboard.Flags);
    }

    [TestMethod]
    public async Task Capture_DelayCrossingAbsoluteDeadlineDoesNotReadClipboard()
    {
        var time = new MutableTimeProvider();
        var clipboard = new FakeClipboard("original", ["too late"]);
        var delay = new FakeCaptureDelay { OnDelay = () => time.Timestamp = 601 };

        var result = await CreateService(clipboard, delay: delay, timeProvider: time).CaptureAsync(Trigger, CancellationToken.None);

        Assert.AreEqual(SelectionCaptureStatus.Empty, result.Status);
        Assert.AreEqual(0, clipboard.ReadCount);
        Assert.HasCount(1, delay.Delays);
    }

    [TestMethod]
    public void SendInputKeyboard_PasteAndRightArrowSendCompleteSequences()
    {
        var native = new FakeInputNativeApi([4, 2]);
        var keyboard = new SendInputKeyboard(native);
        keyboard.SendPaste();
        keyboard.SendRightArrow();
        Assert.AreEqual((ushort)0x56, native.Batches[0][1].Data.Keyboard.VirtualKey);
        Assert.AreEqual((ushort)0x27, native.Batches[1][0].Data.Keyboard.VirtualKey);
    }

    private static void AssertFailure(SelectionCaptureResult result, SelectionCaptureFailure failure)
    {
        Assert.AreEqual(SelectionCaptureStatus.Failed, result.Status);
        Assert.AreEqual(failure, result.Failure);
        Assert.IsNull(result.Selection);
    }

    private static SelectionCaptureService CreateService(
        FakeClipboard clipboard,
        FakeKeyboard? keyboard = null,
        FakeForeground? foreground = null,
        FakeCaptureDelay? delay = null,
        TimeProvider? timeProvider = null,
        ITextSelectionReader? directSelection = null) =>
        new(
            clipboard,
            keyboard ?? new FakeKeyboard(),
            foreground ?? new FakeForeground(),
            delay ?? new FakeCaptureDelay(),
            timeProvider ?? new FixedTimeProvider(),
            directSelection);
}

internal sealed class FakeTextSelectionReader(DirectSelectionReadResult result) : ITextSelectionReader
{
    public DirectSelectionReadResult Read(TriggerContext trigger) => result;
}

internal sealed class FixedTimeProvider : TimeProvider
{
    public override long GetTimestamp() => 0;
    public override DateTimeOffset GetUtcNow() => new(2026, 7, 19, 0, 0, 0, TimeSpan.Zero);
}

internal sealed class MutableTimeProvider : TimeProvider
{
    public long Timestamp { get; set; }
    public override long TimestampFrequency => 1_000;
    public override long GetTimestamp() => Timestamp;
}

internal sealed class FakeCaptureDelay : ISelectionCaptureDelay
{
    public List<TimeSpan> Delays { get; } = [];
    public Action? OnDelay { get; set; }
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Delays.Add(delay);
        OnDelay?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

internal sealed class FakeClipboard(string original, IEnumerable<string?> reads) : IClipboardService
{
    private readonly Queue<string?> _reads = new(reads);
    private readonly string _original = original;
    public string? Text { get; private set; } = original;
    public bool RestoreThrows { get; set; }
    public bool CaptureThrows { get; set; }
    public bool SetThrows { get; set; }
    public bool ReadThrows { get; set; }
    public List<string>? Events { get; set; }
    public int CaptureCalls { get; private set; }
    public int SetCalls { get; private set; }
    public int RestoreCalls { get; private set; }
    public int ReadCount { get; private set; }
    public IClipboardSnapshot CaptureSnapshot()
    {
        CaptureCalls++;
        Events?.Add("snapshot");
        if (CaptureThrows)
        {
            throw new InvalidOperationException();
        }
        return new FakeSnapshot(this);
    }
    public string? GetUnicodeText()
    {
        ReadCount++;
        Events?.Add("read");
        if (ReadThrows)
        {
            throw new InvalidOperationException();
        }
        return _reads.Count > 0 ? _reads.Dequeue() ?? Text : Text;
    }
    public void SetText(string text)
    {
        SetCalls++;
        Events?.Add("set");
        if (SetThrows)
        {
            throw new InvalidOperationException();
        }
        Text = text;
    }

    private sealed class FakeSnapshot(FakeClipboard owner) : IClipboardSnapshot
    {
        public void Restore()
        {
            owner.RestoreCalls++;
            owner.Events?.Add("restore");
            if (owner.RestoreThrows)
            {
                throw new InvalidOperationException();
            }
            owner.Text = owner._original;
        }
    }
}

internal sealed class FakeKeyboard : IKeyboardInput
{
    public bool ThrowOnCopy { get; set; }
    public List<string>? Events { get; set; }
    public int CopyCalls { get; private set; }
    public void SendCopy()
    {
        CopyCalls++;
        Events?.Add("copy");
        if (ThrowOnCopy)
        {
            throw new InputInjectionException(5);
        }
    }
    public void SendPaste() { }
    public void SendRightArrow() { }
}

internal sealed class FakeForeground : IForegroundWindowService
{
    public WindowActivationStatus Status { get; set; } = WindowActivationStatus.Activated;
    public List<string>? Events { get; set; }
    public uint PassedProcessId { get; private set; }
    public uint PassedThreadId { get; private set; }
    public ForegroundWindowSnapshot? GetForegroundWindowSnapshot() => null;
    public ScreenPoint? GetCursorPosition() => null;
    public Task<WindowActivationStatus> TryActivateAsync(NativeWindowHandle window, uint expectedProcessId, uint expectedThreadId, CancellationToken cancellationToken)
    {
        Events?.Add("activate");
        PassedProcessId = expectedProcessId;
        PassedThreadId = expectedThreadId;
        return Task.FromResult(Status);
    }
}

internal sealed class FakeInputNativeApi(IEnumerable<uint> results) : IInputNativeApi
{
    private readonly Queue<uint> _results = new(results);
    public List<Input[]> Batches { get; } = [];
    public uint Send(Input[] inputs)
    {
        Batches.Add(inputs.ToArray());
        return _results.Dequeue();
    }
    public int GetLastError() => 5;
}

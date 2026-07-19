using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Selection;
using SelectionAssistant.Infrastructure.Windows;
using SelectionAssistant.Infrastructure.Writeback;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace SelectionAssistant.Infrastructure.Tests.Writeback;

[TestClass]
public sealed class SourceWritebackServiceTests
{
    private static readonly SelectionContext Original = new(
        "original selection",
        new NativeWindowHandle((nint)42),
        "source",
        101,
        202,
        new ScreenPoint(10, 20),
        new DateTimeOffset(2026, 7, 19, 0, 0, 0, TimeSpan.Zero));

    [TestMethod]
    [DataRow(WindowActivationStatus.SourceClosed, WritebackFailureKind.SourceClosed)]
    [DataRow(WindowActivationStatus.ActivationFailed, WritebackFailureKind.ActivationFailed)]
    [DataRow(WindowActivationStatus.InputBlocked, WritebackFailureKind.InputBlocked)]
    public async Task Replace_WhenSourceCannotBeActivated_CopiesOnlyAndNeverPastes(
        WindowActivationStatus activation,
        WritebackFailureKind expectedFailure)
    {
        var fixture = WritebackFixture.Create(activation: activation);

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, expectedFailure);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
        Assert.AreEqual(0, fixture.Capture.Calls);
        Assert.AreEqual(Original.SourceWindow, fixture.Foreground.PassedWindow);
        Assert.AreEqual(Original.SourceProcessId, fixture.Foreground.PassedProcessId);
        Assert.AreEqual(Original.SourceThreadId, fixture.Foreground.PassedThreadId);
        string[] expectedEvents = ["activate", "set:new text"];
        CollectionAssert.AreEqual(expectedEvents, fixture.Events);
    }

    [TestMethod]
    public async Task Replace_WhenCurrentSelectionDiffersOrdinally_CopiesOnly()
    {
        var fixture = WritebackFixture.Create(capturedText: "Original selection");

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.SelectionChanged);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
        Assert.AreEqual(0, fixture.Clipboard.CaptureCalls);
    }

    [TestMethod]
    public async Task Replace_WhenCaptureIdentityDiffers_CopiesOnly()
    {
        var current = Original with { SourceThreadId = 999 };
        var fixture = WritebackFixture.Create(capturedSelection: current);

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.SourceClosed);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
    }

    [TestMethod]
    public async Task Insert_WhenFocusedControlIsExplicitlyReadOnly_CopiesOnlyAndNeverCapturesOrPastes()
    {
        var fixture = WritebackFixture.Create(readOnly: ReadOnlySourceStatus.ReadOnly);

        var result = await fixture.Service.InsertAsync(Original, "addition", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.ReadOnly);
        Assert.AreEqual("addition", fixture.Clipboard.Text);
        Assert.AreEqual(0, fixture.Capture.Calls);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
        Assert.AreEqual(0, fixture.Keyboard.RightCount);
    }

    [TestMethod]
    public async Task Replace_WhenReadOnlyStatusIsUnknown_UsesSelectionVerificationAndSucceeds()
    {
        var fixture = WritebackFixture.Create(readOnly: ReadOnlySourceStatus.Unknown);

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertSuccess(result);
        Assert.AreEqual(1, fixture.Capture.Calls);
        Assert.AreEqual("user clipboard", fixture.Clipboard.Text);
    }

    [TestMethod]
    [DataRow(SelectionCaptureStatus.Empty, SelectionCaptureFailure.None, WritebackFailureKind.SelectionChanged)]
    [DataRow(SelectionCaptureStatus.Oversized, SelectionCaptureFailure.None, WritebackFailureKind.SelectionChanged)]
    [DataRow(SelectionCaptureStatus.Failed, SelectionCaptureFailure.SourceClosed, WritebackFailureKind.SourceClosed)]
    [DataRow(SelectionCaptureStatus.Failed, SelectionCaptureFailure.ActivationFailed, WritebackFailureKind.ActivationFailed)]
    [DataRow(SelectionCaptureStatus.Failed, SelectionCaptureFailure.InputBlocked, WritebackFailureKind.InputBlocked)]
    [DataRow(SelectionCaptureStatus.Failed, SelectionCaptureFailure.ClipboardUnavailable, WritebackFailureKind.InputBlocked)]
    [DataRow(SelectionCaptureStatus.Failed, SelectionCaptureFailure.ClipboardRestoreFailed, WritebackFailureKind.ClipboardRestoreFailed)]
    public async Task Replace_WhenRecaptureFails_CopiesOnly(
        SelectionCaptureStatus status,
        SelectionCaptureFailure captureFailure,
        WritebackFailureKind expectedFailure)
    {
        var captureResult = new SelectionCaptureResult(status, null, captureFailure, 0);
        var fixture = WritebackFixture.Create(captureResult: captureResult);

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, expectedFailure);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
        Assert.AreEqual(0, fixture.Clipboard.CaptureCalls);
    }

    [TestMethod]
    public async Task Replace_VerifiedSelectionSnapshotsAfterCapturePastesWaitsAndRestores()
    {
        var fixture = WritebackFixture.Create();

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertSuccess(result);
        string[] expectedEvents = ["activate", "inspect", "capture", "snapshot", "set:new text", "paste", "delay:120", "restore"];
        string[] expectedActions = ["Paste"];
        CollectionAssert.AreEqual(expectedEvents, fixture.Events);
        CollectionAssert.AreEqual(expectedActions, fixture.Keyboard.Actions);
        Assert.AreEqual("user clipboard", fixture.Clipboard.Text);
        Assert.AreEqual(TimeSpan.FromMilliseconds(120), fixture.Delay.Delays.Single());
    }

    [TestMethod]
    public async Task Insert_VerifiedSelectionCollapsesToEndThenPastesOnceAndRestores()
    {
        var fixture = WritebackFixture.Create();

        var result = await fixture.Service.InsertAsync(Original, "addition", CancellationToken.None);

        AssertSuccess(result);
        string[] expectedActions = ["Right", "Paste"];
        CollectionAssert.AreEqual(expectedActions, fixture.Keyboard.Actions);
        Assert.AreEqual("user clipboard", fixture.Clipboard.Text);
    }

    [TestMethod]
    [DataRow("right", 0, 1)]
    [DataRow("paste", 1, 1)]
    public async Task Insert_WhenKeyboardInjectionFails_RestoresThenLeavesResultForCopyFallback(
        string failurePoint,
        int expectedPasteCount,
        int expectedRightCount)
    {
        var fixture = WritebackFixture.Create();
        fixture.Keyboard.FailurePoint = failurePoint;

        var result = await fixture.Service.InsertAsync(Original, "addition", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.InputBlocked);
        Assert.AreEqual(expectedPasteCount, fixture.Keyboard.PasteCount);
        Assert.AreEqual(expectedRightCount, fixture.Keyboard.RightCount);
        Assert.AreEqual("addition", fixture.Clipboard.Text);
        var restoreIndex = fixture.Events.IndexOf("restore");
        Assert.IsGreaterThanOrEqualTo(0, restoreIndex);
        Assert.AreEqual("set:addition", fixture.Events[restoreIndex + 1]);
    }

    [TestMethod]
    public async Task Replace_WhenKeyboardInjectionAndRestoreFail_ReportsClipboardRestoreFailure()
    {
        var fixture = WritebackFixture.Create();
        fixture.Keyboard.FailurePoint = "paste";
        fixture.Clipboard.RestoreThrows = true;

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.ClipboardRestoreFailed);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
    }

    [TestMethod]
    public async Task Replace_WhenSuccessRestoreFails_DoesNotClaimSuccessAndLeavesResultOnClipboard()
    {
        var fixture = WritebackFixture.Create();
        fixture.Clipboard.RestoreThrows = true;

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.ClipboardRestoreFailed);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
        Assert.AreEqual(1, fixture.Keyboard.PasteCount);
    }

    [TestMethod]
    public async Task Replace_WhenPreparingClipboardFails_RestoresSnapshotBeforeCopyFallback()
    {
        var fixture = WritebackFixture.Create();
        fixture.Clipboard.SetFailuresRemaining = 1;

        var result = await fixture.Service.ReplaceAsync(Original, "new text", CancellationToken.None);

        AssertFallback(result, WritebackFailureKind.InputBlocked);
        Assert.AreEqual(1, fixture.Clipboard.RestoreCalls);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
    }

    [TestMethod]
    public void ReadOnlyInspector_AncestorWalkContinuesPastDifferentChildWindowHandle()
    {
        nint[] ancestorHandles = [(nint)77, Original.SourceWindow.Value];

        var belongs = UiAutomationReadOnlySourceInspector.HasSourceWindowInAncestry(
            ancestorHandles,
            Original.SourceWindow);

        Assert.IsTrue(belongs);
    }

    [TestMethod]
    public async Task Replace_WhenCancelledBeforeActivation_DoesNotTouchClipboardOrKeyboard()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var fixture = WritebackFixture.Create();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.Service.ReplaceAsync(Original, "new text", cancellation.Token));

        Assert.AreEqual("user clipboard", fixture.Clipboard.Text);
        Assert.AreEqual(0, fixture.Foreground.Calls);
        Assert.AreEqual(0, fixture.Keyboard.PasteCount);
    }

    [TestMethod]
    public async Task Replace_WhenCancelledDuringSettleDelay_RestoresClipboardThenRethrows()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = WritebackFixture.Create();
        fixture.Delay.OnDelay = cancellation.Cancel;

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => fixture.Service.ReplaceAsync(Original, "new text", cancellation.Token));

        Assert.AreEqual("user clipboard", fixture.Clipboard.Text);
        Assert.AreEqual(1, fixture.Clipboard.RestoreCalls);
    }

    [TestMethod]
    public async Task Replace_WhenCancellationRestoreFails_ReturnsExplicitRestoreFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = WritebackFixture.Create();
        fixture.Delay.OnDelay = cancellation.Cancel;
        fixture.Clipboard.RestoreThrows = true;

        var result = await fixture.Service.ReplaceAsync(Original, "new text", cancellation.Token);

        AssertFallback(result, WritebackFailureKind.ClipboardRestoreFailed);
        Assert.AreEqual("new text", fixture.Clipboard.Text);
    }

    private static void AssertFallback(WritebackResult result, WritebackFailureKind failure)
    {
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.FellBackToCopy);
        Assert.AreEqual(failure, result.FailureKind);
    }

    private static void AssertSuccess(WritebackResult result)
    {
        Assert.IsTrue(result.Succeeded);
        Assert.IsFalse(result.FellBackToCopy);
        Assert.AreEqual(WritebackFailureKind.None, result.FailureKind);
    }

    private sealed class WritebackFixture
    {
        private WritebackFixture(
            List<string> events,
            RecordingForeground foreground,
            RecordingCapture capture,
            RecordingClipboard clipboard,
            RecordingKeyboard keyboard,
            RecordingReadOnlyInspector readOnly,
            RecordingWritebackDelay delay)
        {
            Events = events;
            Foreground = foreground;
            Capture = capture;
            Clipboard = clipboard;
            Keyboard = keyboard;
            Delay = delay;
            Service = new SourceWritebackService(
                clipboard,
                keyboard,
                foreground,
                capture,
                readOnly,
                delay);
        }

        public List<string> Events { get; }
        public RecordingForeground Foreground { get; }
        public RecordingCapture Capture { get; }
        public RecordingClipboard Clipboard { get; }
        public RecordingKeyboard Keyboard { get; }
        public RecordingWritebackDelay Delay { get; }
        public SourceWritebackService Service { get; }

        public static WritebackFixture Create(
            WindowActivationStatus activation = WindowActivationStatus.Activated,
            string? capturedText = null,
            SelectionContext? capturedSelection = null,
            SelectionCaptureResult? captureResult = null,
            ReadOnlySourceStatus readOnly = ReadOnlySourceStatus.Editable)
        {
            var events = new List<string>();
            var selection = capturedSelection ?? Original with { Text = capturedText ?? Original.Text };
            var result = captureResult ?? new SelectionCaptureResult(
                SelectionCaptureStatus.Success,
                selection,
                SelectionCaptureFailure.None,
                selection.Text.Length);
            var foreground = new RecordingForeground(events) { Status = activation };
            var capture = new RecordingCapture(events) { Result = result };
            var clipboard = new RecordingClipboard(events, "user clipboard");
            var keyboard = new RecordingKeyboard(events);
            var inspector = new RecordingReadOnlyInspector(events) { Status = readOnly };
            var delay = new RecordingWritebackDelay(events);
            return new WritebackFixture(events, foreground, capture, clipboard, keyboard, inspector, delay);
        }
    }

    private sealed class RecordingForeground(List<string> events) : IForegroundWindowService
    {
        public WindowActivationStatus Status { get; set; } = WindowActivationStatus.Activated;
        public int Calls { get; private set; }
        public NativeWindowHandle PassedWindow { get; private set; }
        public uint PassedProcessId { get; private set; }
        public uint PassedThreadId { get; private set; }
        public ForegroundWindowSnapshot? GetForegroundWindowSnapshot() => null;
        public ScreenPoint? GetCursorPosition() => null;
        public Task<WindowActivationStatus> TryActivateAsync(
            NativeWindowHandle window,
            uint expectedProcessId,
            uint expectedThreadId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            PassedWindow = window;
            PassedProcessId = expectedProcessId;
            PassedThreadId = expectedThreadId;
            events.Add("activate");
            return Task.FromResult(Status);
        }
    }

    private sealed class RecordingCapture(List<string> events) : ISelectionCaptureService
    {
        public required SelectionCaptureResult Result { get; set; }
        public int Calls { get; private set; }
        public TriggerContext? Trigger { get; private set; }
        public Task<SelectionCaptureResult> CaptureAsync(TriggerContext trigger, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            Trigger = trigger;
            events.Add("capture");
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingClipboard(List<string> events, string initialText) : IClipboardService
    {
        private readonly List<string> _events = events;
        public string Text { get; private set; } = initialText;
        public int CaptureCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public bool RestoreThrows { get; set; }
        public int SetFailuresRemaining { get; set; }

        public IClipboardSnapshot CaptureSnapshot()
        {
            CaptureCalls++;
            _events.Add("snapshot");
            return new Snapshot(this, Text);
        }

        public string GetUnicodeText() => Text;

        public void SetText(string text)
        {
            _events.Add($"set:{text}");
            if (SetFailuresRemaining > 0)
            {
                SetFailuresRemaining--;
                throw new InvalidOperationException("set failed");
            }
            Text = text;
        }

        private sealed class Snapshot(RecordingClipboard owner, string text) : IClipboardSnapshot
        {
            public void Restore()
            {
                owner.RestoreCalls++;
                owner.Text = text;
                owner._events.Add("restore");
                if (owner.RestoreThrows)
                {
                    throw new InvalidOperationException("restore failed");
                }
            }
        }
    }

    private sealed class RecordingKeyboard(List<string> events) : IKeyboardInput
    {
        public List<string> Actions { get; } = [];
        public string? FailurePoint { get; set; }
        public int PasteCount { get; private set; }
        public int RightCount { get; private set; }
        public void SendCopy() => throw new AssertFailedException("Writeback must capture through ISelectionCaptureService.");

        public void SendPaste()
        {
            PasteCount++;
            Actions.Add("Paste");
            events.Add("paste");
            if (FailurePoint == "paste")
            {
                throw new InputInjectionException(5);
            }
        }

        public void SendRightArrow()
        {
            RightCount++;
            Actions.Add("Right");
            events.Add("right");
            if (FailurePoint == "right")
            {
                throw new InputInjectionException(5);
            }
        }
    }

    private sealed class RecordingReadOnlyInspector(List<string> events) : IReadOnlySourceInspector
    {
        public ReadOnlySourceStatus Status { get; set; }
        public ReadOnlySourceStatus Inspect(NativeWindowHandle sourceWindow, uint expectedProcessId)
        {
            events.Add("inspect");
            return Status;
        }
    }

    private sealed class RecordingWritebackDelay(List<string> events) : IWritebackDelay
    {
        public List<TimeSpan> Delays { get; } = [];
        public Action? OnDelay { get; set; }
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Delays.Add(delay);
            events.Add($"delay:{delay.TotalMilliseconds:0}");
            OnDelay?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}

[TestClass]
[TestCategory("Integration")]
[DoNotParallelize]
public sealed class SourceWritebackServiceHarnessIntegrationTests
{
    private const string PreservedClipboard = "writeback integration clipboard";
    private const string OriginalFirstText = "Prefix stable selected text suffix";
    private const string OriginalSecondText = "Second alternate selected text ending";
    private const string OriginalReadOnlyText = "Fixed read-only selection source";

    [TestMethod]
    public Task RealHarness_ReplaceVerifiedSelectionAndRestoreClipboard() =>
        RunWithHarnessAsync(async fixture =>
        {
            var original = await fixture.CaptureSelectionAsync();

            var result = await fixture.Writeback.ReplaceAsync(
                original,
                "replacement",
                CancellationToken.None);

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual("Prefix replacement suffix", fixture.ReadText("EditableSource"));
            Assert.AreEqual(PreservedClipboard, fixture.Clipboard.GetUnicodeText());
        });

    [TestMethod]
    public Task RealHarness_InsertAtVerifiedSelectionEndAndRestoreClipboard() =>
        RunWithHarnessAsync(async fixture =>
        {
            var original = await fixture.CaptureSelectionAsync();

            var result = await fixture.Writeback.InsertAsync(
                original,
                " addition",
                CancellationToken.None);

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(
                "Prefix stable selected text addition suffix",
                fixture.ReadText("EditableSource"));
            Assert.AreEqual(PreservedClipboard, fixture.Clipboard.GetUnicodeText());
        });

    [TestMethod]
    public Task RealHarness_SwitchingToSecondEditorRejectsPasteAndCopiesResult() =>
        RunWithHarnessAsync(async fixture =>
        {
            var original = await fixture.CaptureSelectionAsync();
            fixture.Invoke("SelectSecond");

            var result = await fixture.Writeback.ReplaceAsync(
                original,
                "must not paste",
                CancellationToken.None);

            AssertFallback(result, WritebackFailureKind.SelectionChanged);
            Assert.AreEqual(OriginalFirstText, fixture.ReadText("EditableSource"));
            Assert.AreEqual(OriginalSecondText, fixture.ReadText("SecondEditableSource"));
            Assert.AreEqual("must not paste", fixture.Clipboard.GetUnicodeText());
        });

    [TestMethod]
    public Task RealHarness_ChangedSelectionRejectsPasteAndCopiesResult() =>
        RunWithHarnessAsync(async fixture =>
        {
            var original = await fixture.CaptureSelectionAsync();
            fixture.Invoke("ChangeFirstSelection");

            var result = await fixture.Writeback.InsertAsync(
                original,
                "must not paste",
                CancellationToken.None);

            AssertFallback(result, WritebackFailureKind.SelectionChanged);
            Assert.AreEqual(OriginalFirstText, fixture.ReadText("EditableSource"));
            Assert.AreEqual("must not paste", fixture.Clipboard.GetUnicodeText());
        });

    [TestMethod]
    public Task RealHarness_ClosedSourceRejectsPasteAndCopiesResult() =>
        RunWithHarnessAsync(async fixture =>
        {
            var original = await fixture.CaptureSelectionAsync();
            fixture.StopHarness();

            var result = await fixture.Writeback.ReplaceAsync(
                original,
                "closed source result",
                CancellationToken.None);

            AssertFallback(result, WritebackFailureKind.SourceClosed);
            Assert.AreEqual("closed source result", fixture.Clipboard.GetUnicodeText());
        });

    [TestMethod]
    public Task RealHarness_ReadOnlyFocusedControlRejectsPasteAndCopiesResult() =>
        RunWithHarnessAsync(async fixture =>
        {
            var original = await fixture.CaptureSelectionAsync("SelectReadOnly");

            var result = await fixture.Writeback.ReplaceAsync(
                original,
                "must not paste",
                CancellationToken.None);

            AssertFallback(result, WritebackFailureKind.ReadOnly);
            Assert.AreEqual(OriginalReadOnlyText, fixture.ReadText("ReadOnlySource"));
            Assert.AreEqual("must not paste", fixture.Clipboard.GetUnicodeText());
        });

    private static void AssertFallback(WritebackResult result, WritebackFailureKind failure)
    {
        Assert.IsFalse(result.Succeeded);
        Assert.IsTrue(result.FellBackToCopy);
        Assert.AreEqual(failure, result.FailureKind);
    }

    private static async Task RunWithHarnessAsync(Func<RealHarnessFixture, Task> test)
    {
        RequireInteractiveDesktop();
        using var clipboard = new ClipboardService();
        var userClipboard = CaptureUserClipboardOrInconclusive(clipboard);
        try
        {
            clipboard.SetText(PreservedClipboard);
            using var fixture = RealHarnessFixture.Start(clipboard);
            await test(fixture);
        }
        finally
        {
            userClipboard.Restore();
        }
    }

    private static void RequireInteractiveDesktop()
    {
        if (!Environment.UserInteractive || Process.GetCurrentProcess().SessionId == 0)
        {
            Assert.Inconclusive("An interactive Windows desktop is required for the real writeback test.");
        }
    }

    private static IClipboardSnapshot CaptureUserClipboardOrInconclusive(ClipboardService clipboard)
    {
        try
        {
            return clipboard.CaptureSnapshot();
        }
        catch (COMException exception) when (exception.ErrorCode == unchecked((int)0x800401D0))
        {
            Assert.Inconclusive("CLIPBRD_E_CANT_OPEN occurred before any clipboard write. No clipboard data was changed.");
            throw;
        }
        catch (InvalidOperationException exception) when (
            exception is ClipboardAccessException or ClipboardSnapshotException)
        {
            Assert.Inconclusive(
                "The existing clipboard could not be preserved completely. No clipboard data was changed.");
            throw;
        }
    }

    private sealed class RealHarnessFixture : IDisposable
    {
        private Process? _process;

        private RealHarnessFixture(
            Process process,
            nint window,
            uint processId,
            uint threadId,
            ClipboardService clipboard)
        {
            _process = process;
            Window = window;
            ProcessId = processId;
            ThreadId = threadId;
            Clipboard = clipboard;
            var keyboard = new SendInputKeyboard();
            var foreground = new ForegroundWindowService(TimeProvider.System);
            Capture = new SelectionCaptureService(
                clipboard,
                keyboard,
                foreground,
                TimeProvider.System);
            Writeback = new SourceWritebackService(
                clipboard,
                keyboard,
                foreground,
                Capture,
                TimeProvider.System);
        }

        public nint Window { get; }
        public uint ProcessId { get; }
        public uint ThreadId { get; }
        public ClipboardService Clipboard { get; }
        public SelectionCaptureService Capture { get; }
        public SourceWritebackService Writeback { get; }

        public static RealHarnessFixture Start(ClipboardService clipboard)
        {
            var executable = Path.Combine(
                AppContext.BaseDirectory,
                "SelectionSourceHarness",
                "SelectionSource.exe");
            Assert.IsTrue(File.Exists(executable), "SelectionSource harness was not copied to the test output.");
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false
            })!;
            process.WaitForInputIdle(10_000);
            var window = WaitForMainWindow(process);
            var native = new WindowNativeApi();
            var threadId = native.GetWindowThreadProcessId(window, out var processId);
            Assert.AreNotEqual(0u, threadId);
            return new RealHarnessFixture(process, window, processId, threadId, clipboard);
        }

        public async Task<SelectionContext> CaptureSelectionAsync(
            string selectionCommand = "SelectFirst")
        {
            SelectionCaptureResult? result = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                Invoke(selectionCommand);
                result = await Capture.CaptureAsync(
                    new TriggerContext(
                        new NativeWindowHandle(Window),
                        "SelectionSource",
                        ProcessId,
                        ThreadId,
                        new ScreenPoint(20, 20),
                        TriggerCause.HotKey),
                    CancellationToken.None);
                if (result.Status == SelectionCaptureStatus.Success)
                {
                    return result.Selection!;
                }
            }

            Assert.Fail(
                $"Unable to establish the selected-text integration precondition after three attempts. " +
                $"Status={result?.Status}; Failure={result?.Failure}.");
            return null!;
        }

        public string ReadText(string automationId)
        {
            var element = Find(automationId);
            Assert.IsTrue(element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern));
            return ((ValuePattern)pattern).Current.Value;
        }

        public void Invoke(string automationId)
        {
            var element = Find(automationId);
            Assert.IsTrue(element.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern));
            ((InvokePattern)pattern).Invoke();
            Thread.Sleep(50);
        }

        public void StopHarness()
        {
            var process = _process;
            if (process is null)
            {
                return;
            }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }

        public void Dispose()
        {
            var process = _process;
            _process = null;
            if (process is null)
            {
                return;
            }

            using (process)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5_000);
                }
            }
        }

        private AutomationElement Find(string automationId)
        {
            var root = AutomationElement.FromHandle(Window);
            Assert.IsNotNull(root);
            var element = root.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));
            Assert.IsNotNull(element, $"Automation element '{automationId}' was not found.");
            return element;
        }

        private static nint WaitForMainWindow(Process process)
        {
            var timeout = Stopwatch.StartNew();
            while (timeout.Elapsed < TimeSpan.FromSeconds(10))
            {
                process.Refresh();
                if (process.MainWindowHandle != 0)
                {
                    return process.MainWindowHandle;
                }
                Thread.Sleep(25);
            }

            Assert.Fail("Harness window did not become ready.");
            return 0;
        }
    }
}

using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Selection;
using System.Runtime.ExceptionServices;
using System.Windows.Automation;

namespace SelectionAssistant.Infrastructure.Writeback;

internal enum ReadOnlySourceStatus
{
    Unknown,
    Editable,
    ReadOnly
}

internal interface IReadOnlySourceInspector
{
    ReadOnlySourceStatus Inspect(NativeWindowHandle sourceWindow, uint expectedProcessId);
}

internal interface IWritebackDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

internal sealed class TimeProviderWritebackDelay(TimeProvider timeProvider) : IWritebackDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, timeProvider, cancellationToken);
}

internal sealed class UiAutomationReadOnlySourceInspector : IReadOnlySourceInspector
{
    public ReadOnlySourceStatus Inspect(NativeWindowHandle sourceWindow, uint expectedProcessId)
    {
        try
        {
            var source = AutomationElement.FromHandle(sourceWindow.Value);
            var focused = AutomationElement.FocusedElement;
            if (source is null || focused is null ||
                source.Current.ProcessId != expectedProcessId ||
                focused.Current.ProcessId != expectedProcessId ||
                !BelongsToSourceWindow(focused, sourceWindow))
            {
                return ReadOnlySourceStatus.Unknown;
            }

            var enabled = focused.GetCurrentPropertyValue(AutomationElement.IsEnabledProperty, true);
            if (enabled is bool isEnabled && !isEnabled)
            {
                return ReadOnlySourceStatus.ReadOnly;
            }

            var readOnly = focused.GetCurrentPropertyValue(ValuePattern.IsReadOnlyProperty, true);
            return readOnly is bool isReadOnly
                ? isReadOnly ? ReadOnlySourceStatus.ReadOnly : ReadOnlySourceStatus.Editable
                : ReadOnlySourceStatus.Unknown;
        }
        catch (Exception)
        {
            return ReadOnlySourceStatus.Unknown;
        }
    }

    private static bool BelongsToSourceWindow(
        AutomationElement focused,
        NativeWindowHandle sourceWindow) =>
        HasSourceWindowInAncestry(EnumerateAncestorWindowHandles(focused), sourceWindow);

    private static IEnumerable<nint> EnumerateAncestorWindowHandles(AutomationElement focused)
    {
        var current = focused;
        for (var depth = 0; depth < 64 && current is not null; depth++)
        {
            var nativeHandle = current.GetCurrentPropertyValue(
                AutomationElement.NativeWindowHandleProperty,
                true);
            if (nativeHandle is int handle && handle != 0)
            {
                yield return (nint)handle;
            }

            current = TreeWalker.RawViewWalker.GetParent(current);
        }
    }

    internal static bool HasSourceWindowInAncestry(
        IEnumerable<nint> ancestorWindowHandles,
        NativeWindowHandle sourceWindow)
    {
        ArgumentNullException.ThrowIfNull(ancestorWindowHandles);
        return ancestorWindowHandles.Any(handle => handle == sourceWindow.Value);
    }
}

public sealed class SourceWritebackService : ISourceWritebackService
{
    private static readonly TimeSpan ClipboardSettleDelay = TimeSpan.FromMilliseconds(120);

    private readonly IClipboardService _clipboard;
    private readonly IKeyboardInput _keyboard;
    private readonly IForegroundWindowService _foreground;
    private readonly ISelectionCaptureService _capture;
    private readonly IReadOnlySourceInspector _readOnlyInspector;
    private readonly IWritebackDelay _delay;

    public SourceWritebackService(
        IClipboardService clipboard,
        IKeyboardInput keyboard,
        IForegroundWindowService foreground,
        ISelectionCaptureService capture,
        TimeProvider timeProvider)
        : this(
            clipboard,
            keyboard,
            foreground,
            capture,
            new UiAutomationReadOnlySourceInspector(),
            new TimeProviderWritebackDelay(
                timeProvider ?? throw new ArgumentNullException(nameof(timeProvider))))
    {
    }

    internal SourceWritebackService(
        IClipboardService clipboard,
        IKeyboardInput keyboard,
        IForegroundWindowService foreground,
        ISelectionCaptureService capture,
        IReadOnlySourceInspector readOnlyInspector,
        IWritebackDelay delay)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(keyboard);
        ArgumentNullException.ThrowIfNull(foreground);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(readOnlyInspector);
        ArgumentNullException.ThrowIfNull(delay);

        _clipboard = clipboard;
        _keyboard = keyboard;
        _foreground = foreground;
        _capture = capture;
        _readOnlyInspector = readOnlyInspector;
        _delay = delay;
    }

    public Task<WritebackResult> ReplaceAsync(
        SelectionContext original,
        string result,
        CancellationToken cancellationToken) =>
        WriteAsync(original, result, insert: false, cancellationToken);

    public Task<WritebackResult> InsertAsync(
        SelectionContext original,
        string result,
        CancellationToken cancellationToken) =>
        WriteAsync(original, result, insert: true, cancellationToken);

    private async Task<WritebackResult> WriteAsync(
        SelectionContext original,
        string result,
        bool insert,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(result);
        cancellationToken.ThrowIfCancellationRequested();

        WindowActivationStatus activation;
        try
        {
            activation = await _foreground.TryActivateAsync(
                original.SourceWindow,
                original.SourceProcessId,
                original.SourceThreadId,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return FallBackToCopy(result, WritebackFailureKind.ActivationFailed);
        }

        if (activation != WindowActivationStatus.Activated)
        {
            return FallBackToCopy(result, MapActivationFailure(activation));
        }

        var readOnly = InspectReadOnly(original);
        if (readOnly == ReadOnlySourceStatus.ReadOnly)
        {
            return FallBackToCopy(result, WritebackFailureKind.ReadOnly);
        }

        var trigger = new TriggerContext(
            original.SourceWindow,
            original.SourceProcessName,
            original.SourceProcessId,
            original.SourceThreadId,
            original.MousePosition,
            TriggerCause.HotKey);

        SelectionCaptureResult current;
        try
        {
            current = await _capture.CaptureAsync(trigger, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return FallBackToCopy(result, WritebackFailureKind.InputBlocked);
        }

        var verificationFailure = VerifyCurrentSelection(original, current);
        if (verificationFailure != WritebackFailureKind.None)
        {
            return FallBackToCopy(result, verificationFailure);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await ApplyVerifiedWriteAsync(result, insert, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WritebackResult> ApplyVerifiedWriteAsync(
        string result,
        bool insert,
        CancellationToken cancellationToken)
    {
        IClipboardSnapshot snapshot;
        try
        {
            snapshot = _clipboard.CaptureSnapshot();
        }
        catch (Exception)
        {
            return FallBackToCopy(result, WritebackFailureKind.InputBlocked);
        }

        try
        {
            _clipboard.SetText(result);
        }
        catch (Exception)
        {
            try
            {
                snapshot.Restore();
            }
            catch (Exception)
            {
                SetResultBestEffort(result);
                return Failed(WritebackFailureKind.ClipboardRestoreFailed);
            }

            return FallBackToCopy(result, WritebackFailureKind.InputBlocked);
        }

        ExceptionDispatchInfo? cancellation = null;
        WritebackFailureKind operationFailure = WritebackFailureKind.None;
        try
        {
            if (insert)
            {
                _keyboard.SendRightArrow();
            }

            _keyboard.SendPaste();
            await _delay.DelayAsync(ClipboardSettleDelay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellation = ExceptionDispatchInfo.Capture(exception);
        }
        catch (Exception)
        {
            operationFailure = WritebackFailureKind.InputBlocked;
        }

        try
        {
            snapshot.Restore();
        }
        catch (Exception)
        {
            SetResultBestEffort(result);
            return Failed(WritebackFailureKind.ClipboardRestoreFailed);
        }

        if (operationFailure != WritebackFailureKind.None)
        {
            return FallBackToCopy(result, operationFailure);
        }

        cancellation?.Throw();
        return new WritebackResult(true, false, WritebackFailureKind.None);
    }

    private ReadOnlySourceStatus InspectReadOnly(SelectionContext original)
    {
        try
        {
            return _readOnlyInspector.Inspect(original.SourceWindow, original.SourceProcessId);
        }
        catch (Exception)
        {
            return ReadOnlySourceStatus.Unknown;
        }
    }

    private WritebackResult FallBackToCopy(string result, WritebackFailureKind failure)
    {
        _clipboard.SetText(result);
        return Failed(failure);
    }

    private void SetResultBestEffort(string result)
    {
        try
        {
            _clipboard.SetText(result);
        }
        catch (Exception)
        {
            // The restore failure remains the primary and explicitly reported failure.
        }
    }

    private static WritebackFailureKind VerifyCurrentSelection(
        SelectionContext original,
        SelectionCaptureResult current)
    {
        if (current.Status != SelectionCaptureStatus.Success || current.Selection is null)
        {
            return MapCaptureFailure(current);
        }

        var selection = current.Selection;
        if (selection.SourceWindow != original.SourceWindow ||
            selection.SourceProcessId != original.SourceProcessId ||
            selection.SourceThreadId != original.SourceThreadId)
        {
            return WritebackFailureKind.SourceClosed;
        }

        return string.Equals(selection.Text, original.Text, StringComparison.Ordinal)
            ? WritebackFailureKind.None
            : WritebackFailureKind.SelectionChanged;
    }

    private static WritebackFailureKind MapCaptureFailure(SelectionCaptureResult current) =>
        current.Failure switch
        {
            SelectionCaptureFailure.SourceClosed => WritebackFailureKind.SourceClosed,
            SelectionCaptureFailure.ActivationFailed => WritebackFailureKind.ActivationFailed,
            SelectionCaptureFailure.InputBlocked => WritebackFailureKind.InputBlocked,
            SelectionCaptureFailure.ClipboardUnavailable => WritebackFailureKind.InputBlocked,
            SelectionCaptureFailure.ClipboardRestoreFailed => WritebackFailureKind.ClipboardRestoreFailed,
            _ => WritebackFailureKind.SelectionChanged
        };

    private static WritebackFailureKind MapActivationFailure(WindowActivationStatus activation) =>
        activation switch
        {
            WindowActivationStatus.SourceClosed => WritebackFailureKind.SourceClosed,
            WindowActivationStatus.InputBlocked => WritebackFailureKind.InputBlocked,
            _ => WritebackFailureKind.ActivationFailed
        };

    private static WritebackResult Failed(WritebackFailureKind failure) =>
        new(false, true, failure);
}

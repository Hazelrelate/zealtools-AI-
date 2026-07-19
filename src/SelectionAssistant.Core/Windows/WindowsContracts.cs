using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Settings;
using System.Diagnostics.CodeAnalysis;

namespace SelectionAssistant.Core.Windows;

public enum TriggerCause { HotKey, MouseUp }

public sealed record TriggerContext(
    NativeWindowHandle Window,
    string ProcessName,
    uint ProcessId,
    uint ThreadId,
    ScreenPoint MousePosition,
    TriggerCause Cause);

public interface ITriggerService : IDisposable
{
    event EventHandler<TriggerContext>? Triggered;
    void Start(AppSettings settings);
    void Reconfigure(AppSettings settings);
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "The implementation plan freezes this public contract name.")]
    void Stop();
}

public interface IClipboardSnapshot
{
    void Restore();
}

public interface IClipboardService
{
    IClipboardSnapshot CaptureSnapshot();
    string? GetUnicodeText();
    void SetText(string text);
}

public interface IKeyboardInput
{
    void SendCopy();
    void SendPaste();
    void SendRightArrow();
}

public sealed record ForegroundWindowSnapshot(
    NativeWindowHandle Window,
    string ProcessName,
    uint ProcessId,
    uint ThreadId);

public enum WindowActivationStatus { Activated, SourceClosed, ActivationFailed, InputBlocked }

public interface IForegroundWindowService
{
    ForegroundWindowSnapshot? GetForegroundWindowSnapshot();
    ScreenPoint? GetCursorPosition();
    Task<WindowActivationStatus> TryActivateAsync(
        NativeWindowHandle window,
        uint expectedProcessId,
        uint expectedThreadId,
        CancellationToken cancellationToken);
}

public enum SelectionCaptureStatus { Success, Empty, Oversized, Failed }

public enum SelectionCaptureFailure
{
    None,
    SourceClosed,
    ActivationFailed,
    InputBlocked,
    ClipboardUnavailable,
    ClipboardRestoreFailed
}

public sealed record SelectionCaptureResult(
    SelectionCaptureStatus Status,
    SelectionContext? Selection,
    SelectionCaptureFailure Failure,
    int CharacterCount)
{
    public static SelectionCaptureResult Empty() =>
        new(SelectionCaptureStatus.Empty, null, SelectionCaptureFailure.None, 0);
}

public interface ISelectionCaptureService
{
    Task<SelectionCaptureResult> CaptureAsync(
        TriggerContext trigger,
        CancellationToken cancellationToken);
}

public enum WritebackFailureKind
{
    None,
    SourceClosed,
    ActivationFailed,
    InputBlocked,
    SelectionChanged,
    ReadOnly,
    ClipboardRestoreFailed
}

public sealed record WritebackResult(
    bool Succeeded,
    bool FellBackToCopy,
    WritebackFailureKind FailureKind);

public interface ISourceWritebackService
{
    Task<WritebackResult> ReplaceAsync(
        SelectionContext original,
        string result,
        CancellationToken cancellationToken);

    Task<WritebackResult> InsertAsync(
        SelectionContext original,
        string result,
        CancellationToken cancellationToken);
}

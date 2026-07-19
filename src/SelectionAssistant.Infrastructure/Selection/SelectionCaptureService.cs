using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using System.Runtime.ExceptionServices;

namespace SelectionAssistant.Infrastructure.Selection;

internal interface ISelectionCaptureDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

internal sealed class TimeProviderCaptureDelay(TimeProvider timeProvider) : ISelectionCaptureDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, timeProvider, cancellationToken);
}

public sealed class SelectionCaptureService : ISelectionCaptureService
{
    private static readonly TimeSpan[] ReadDeadlines =
    [
        TimeSpan.FromMilliseconds(80),
        TimeSpan.FromMilliseconds(240),
        TimeSpan.FromMilliseconds(600)
    ];

    private readonly IClipboardService _clipboard;
    private readonly IKeyboardInput _keyboard;
    private readonly IForegroundWindowService _foreground;
    private readonly ITextSelectionReader _directSelection;
    private readonly ISelectionCaptureDelay _delay;
    private readonly TimeProvider _timeProvider;

    public SelectionCaptureService(
        IClipboardService clipboard,
        IKeyboardInput keyboard,
        IForegroundWindowService foreground,
        TimeProvider timeProvider)
        : this(
            clipboard,
            keyboard,
            foreground,
            new TimeProviderCaptureDelay(timeProvider),
            timeProvider,
            new UiAutomationSelectionReader())
    {
    }

    internal SelectionCaptureService(
        IClipboardService clipboard,
        IKeyboardInput keyboard,
        IForegroundWindowService foreground,
        ISelectionCaptureDelay delay,
        TimeProvider timeProvider,
        ITextSelectionReader? directSelection = null)
    {
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(keyboard);
        ArgumentNullException.ThrowIfNull(foreground);
        ArgumentNullException.ThrowIfNull(delay);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _clipboard = clipboard;
        _keyboard = keyboard;
        _foreground = foreground;
        _delay = delay;
        _timeProvider = timeProvider;
        _directSelection = directSelection ?? new NullTextSelectionReader();
    }

    public async Task<SelectionCaptureResult> CaptureAsync(
        TriggerContext trigger,
        CancellationToken cancellationToken)
    {
        var activation = await _foreground.TryActivateAsync(
            trigger.Window,
            trigger.ProcessId,
            trigger.ThreadId,
            cancellationToken).ConfigureAwait(false);
        if (activation != WindowActivationStatus.Activated)
        {
            return ActivationFailure(activation);
        }

        DirectSelectionReadResult direct;
        try
        {
            direct = _directSelection.Read(trigger);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // UI Automation providers are implemented by the source process
            // and can disappear or fail independently. Clipboard capture
            // remains the compatibility fallback.
            direct = DirectSelectionReadResult.Unsupported();
        }
        if (direct.IsSupported)
        {
            return CreateResult(direct.Text, trigger);
        }

        IClipboardSnapshot? snapshot = null;
        SelectionCaptureResult? result = null;
        ExceptionDispatchInfo? cancellation = null;
        try
        {
            snapshot = _clipboard.CaptureSnapshot();
            var sentinel = $"SelectionAssistant:{Guid.NewGuid():D}";
            _clipboard.SetText(sentinel);

            var inputAccepted = true;
            try
            {
                _keyboard.SendCopy();
            }
            catch (InputInjectionException)
            {
                result = Failed(SelectionCaptureFailure.InputBlocked);
                inputAccepted = false;
            }

            string? copiedText = null;
            if (inputAccepted)
            {
                var started = _timeProvider.GetTimestamp();
                foreach (var readDeadline in ReadDeadlines)
                {
                    var elapsed = _timeProvider.GetElapsedTime(started);
                    if (elapsed > ReadDeadlines[^1])
                    {
                        break;
                    }

                    var wait = readDeadline - elapsed;
                    var untilFinalDeadline = ReadDeadlines[^1] - elapsed;
                    wait = wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
                    wait = wait > untilFinalDeadline ? untilFinalDeadline : wait;
                    await _delay.DelayAsync(wait, cancellationToken).ConfigureAwait(false);

                    if (_timeProvider.GetElapsedTime(started) > ReadDeadlines[^1])
                    {
                        break;
                    }

                    var candidate = _clipboard.GetUnicodeText();
                    if (candidate is not null && !string.Equals(candidate, sentinel, StringComparison.Ordinal))
                    {
                        copiedText = candidate;
                        break;
                    }
                }

                result = CreateResult(copiedText, trigger);
            }
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellation = ExceptionDispatchInfo.Capture(exception);
        }
        catch (Exception)
        {
            result = Failed(SelectionCaptureFailure.ClipboardUnavailable);
        }
        finally
        {
            if (snapshot is not null)
            {
                try
                {
                    snapshot.Restore();
                }
                catch (Exception)
                {
                    result = Failed(SelectionCaptureFailure.ClipboardRestoreFailed);
                    cancellation = null;
                }
            }
        }

        cancellation?.Throw();
        return result ?? Failed(SelectionCaptureFailure.ClipboardUnavailable);
    }

    private SelectionCaptureResult CreateResult(string? copiedText, TriggerContext trigger)
    {
        if (string.IsNullOrWhiteSpace(copiedText))
        {
            return SelectionCaptureResult.Empty();
        }

        if (copiedText.Length > SelectionContext.MaxCharacters)
        {
            return new SelectionCaptureResult(
                SelectionCaptureStatus.Oversized,
                null,
                SelectionCaptureFailure.None,
                copiedText.Length);
        }

        var selection = new SelectionContext(
            copiedText,
            trigger.Window,
            trigger.ProcessName,
            trigger.ProcessId,
            trigger.ThreadId,
            trigger.MousePosition,
            _timeProvider.GetUtcNow());
        return new SelectionCaptureResult(
            SelectionCaptureStatus.Success,
            selection,
            SelectionCaptureFailure.None,
            copiedText.Length);
    }

    private static SelectionCaptureResult ActivationFailure(WindowActivationStatus status) => status switch
    {
        WindowActivationStatus.SourceClosed => Failed(SelectionCaptureFailure.SourceClosed),
        WindowActivationStatus.InputBlocked => Failed(SelectionCaptureFailure.InputBlocked),
        _ => Failed(SelectionCaptureFailure.ActivationFailed)
    };

    private static SelectionCaptureResult Failed(SelectionCaptureFailure failure) =>
        new(SelectionCaptureStatus.Failed, null, failure, 0);
}

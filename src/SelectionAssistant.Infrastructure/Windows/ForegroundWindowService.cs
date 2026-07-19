using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Native;
using System.Runtime.InteropServices;

namespace SelectionAssistant.Infrastructure.Windows;

public sealed class ForegroundWindowService : IForegroundWindowService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);
    private const int MaximumPolls = 10;

    private readonly IWindowNativeApi _native;
    private readonly IProcessInspector _processInspector;
    private readonly TimeProvider _timeProvider;

    public ForegroundWindowService(TimeProvider timeProvider)
        : this(new WindowNativeApi(), new ProcessInspector(), timeProvider)
    {
    }

    internal ForegroundWindowService(
        IWindowNativeApi native,
        IProcessInspector processInspector,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentNullException.ThrowIfNull(processInspector);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _native = native;
        _processInspector = processInspector;
        _timeProvider = timeProvider;
    }

    public ForegroundWindowSnapshot? GetForegroundWindowSnapshot()
    {
        try
        {
            var window = _native.GetForegroundWindow();
            if (window == 0)
            {
                return null;
            }

            var threadId = _native.GetWindowThreadProcessId(window, out var processId);
            if (threadId == 0 || processId == 0)
            {
                return null;
            }

            var processName = _processInspector.GetProcessName(processId);
            return string.IsNullOrWhiteSpace(processName)
                ? null
                : new ForegroundWindowSnapshot(
                    new NativeWindowHandle(window),
                    processName,
                    processId,
                    threadId);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public ScreenPoint? GetCursorPosition()
    {
        try
        {
            return _native.GetCursorPos(out var point)
                ? new ScreenPoint(point.X, point.Y)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<WindowActivationStatus> TryActivateAsync(
        NativeWindowHandle window,
        uint expectedProcessId,
        uint expectedThreadId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (!HasExpectedIdentity(window.Value, expectedProcessId, expectedThreadId))
            {
                return WindowActivationStatus.SourceClosed;
            }

            var integrity = _processInspector.CompareIntegrity(expectedProcessId);
            if (integrity == ProcessIntegrityComparison.Higher)
            {
                return WindowActivationStatus.InputBlocked;
            }

            if (integrity == ProcessIntegrityComparison.Unknown)
            {
                return HasExpectedIdentity(window.Value, expectedProcessId, expectedThreadId)
                    ? WindowActivationStatus.ActivationFailed
                    : WindowActivationStatus.SourceClosed;
            }

            if (!HasExpectedIdentity(window.Value, expectedProcessId, expectedThreadId))
            {
                return WindowActivationStatus.SourceClosed;
            }

            if (_native.GetForegroundWindow() == window.Value)
            {
                return HasExpectedIdentity(window.Value, expectedProcessId, expectedThreadId)
                    ? WindowActivationStatus.Activated
                    : WindowActivationStatus.SourceClosed;
            }

            // SW_RESTORE changes the bounds and snap/maximized state of normal
            // windows. It is only appropriate when the source is minimized.
            if (_native.IsIconic(window.Value))
            {
                _native.ShowWindow(window.Value, NativeMethods.SwRestore);
            }

            _native.SetForegroundWindow(window.Value);

            for (var attempt = 0; attempt < MaximumPolls; attempt++)
            {
                await Task.Delay(PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);

                if (!HasExpectedIdentity(window.Value, expectedProcessId, expectedThreadId))
                {
                    return WindowActivationStatus.SourceClosed;
                }

                if (_native.GetForegroundWindow() == window.Value)
                {
                    if (!HasExpectedIdentity(window.Value, expectedProcessId, expectedThreadId))
                    {
                        return WindowActivationStatus.SourceClosed;
                    }

                    return WindowActivationStatus.Activated;
                }
            }

            return WindowActivationStatus.ActivationFailed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return WindowActivationStatus.ActivationFailed;
        }
    }

    private bool HasExpectedIdentity(nint window, uint expectedProcessId, uint expectedThreadId)
    {
        if (!_native.IsWindow(window))
        {
            return false;
        }

        var actualThreadId = _native.GetWindowThreadProcessId(window, out var actualProcessId);
        return actualThreadId != 0 &&
               actualProcessId == expectedProcessId &&
               actualThreadId == expectedThreadId;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativePoint(int X, int Y);

internal interface IWindowNativeApi
{
    nint GetForegroundWindow();
    bool GetCursorPos(out NativePoint point);
    bool IsWindow(nint window);
    bool IsIconic(nint window);
    uint GetWindowThreadProcessId(nint window, out uint processId);
    bool ShowWindow(nint window, int command);
    bool SetForegroundWindow(nint window);
}

internal sealed class WindowNativeApi : IWindowNativeApi
{
    public nint GetForegroundWindow() => NativeMethods.GetForegroundWindow();
    public bool GetCursorPos(out NativePoint point) => NativeMethods.GetCursorPos(out point);
    public bool IsWindow(nint window) => NativeMethods.IsWindow(window);
    public bool IsIconic(nint window) => NativeMethods.IsIconic(window);
    public uint GetWindowThreadProcessId(nint window, out uint processId) =>
        NativeMethods.GetWindowThreadProcessId(window, out processId);
    public bool ShowWindow(nint window, int command) => NativeMethods.ShowWindow(window, command);
    public bool SetForegroundWindow(nint window) => NativeMethods.SetForegroundWindow(window);
}

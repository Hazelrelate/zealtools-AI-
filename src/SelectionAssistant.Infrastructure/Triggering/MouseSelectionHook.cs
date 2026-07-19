using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Infrastructure.Native;

namespace SelectionAssistant.Infrastructure.Triggering;

public interface IMouseUpSource : IDisposable
{
    event EventHandler<ScreenPoint>? MouseUp;
    void Start();
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Mirrors the trigger lifecycle contract.")]
    void Stop();
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativePoint(int X, int Y);

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct LowLevelMouseData(
    NativePoint Point,
    uint MouseData,
    uint Flags,
    uint Time,
    nuint ExtraInfo);

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate nint LowLevelMouseProc(int code, nuint message, nint data);

internal interface IMouseHookNativeMethods
{
    nint SetHook(LowLevelMouseProc callback);
    bool Unhook(nint hook);
    nint CallNext(nint hook, int code, nuint message, nint data);
}

internal sealed class MouseHookNativeMethods : IMouseHookNativeMethods
{
    public nint SetHook(LowLevelMouseProc callback) =>
        NativeMethods.SetWindowsHookEx(
            NativeMethods.WhMouseLowLevel,
            Marshal.GetFunctionPointerForDelegate(callback),
            0,
            0);

    public bool Unhook(nint hook) => NativeMethods.UnhookWindowsHookEx(hook);

    public nint CallNext(nint hook, int code, nuint message, nint data) =>
        NativeMethods.CallNextHookEx(hook, code, message, data);
}

public sealed class MouseSelectionHook : IMouseUpSource
{
    private const int DragThresholdPixels = 3;
    private const uint DoubleClickWindowMilliseconds = 500;
    private readonly Dispatcher _dispatcher;
    private readonly IMouseHookNativeMethods _native;
    private readonly LowLevelMouseProc _callback;
    private readonly Func<nint, ScreenPoint> _pointReader;
    private nint _hook;
    private NativePoint? _leftButtonDownPoint;
    private NativePoint? _lastClickUpPoint;
    private uint _lastClickUpTime;
    private bool _dragDetected;
    private bool _disposed;

    public MouseSelectionHook(Dispatcher dispatcher)
        : this(dispatcher, new MouseHookNativeMethods(), ReadPoint)
    {
    }

    internal MouseSelectionHook(
        Dispatcher dispatcher,
        IMouseHookNativeMethods native,
        Func<nint, ScreenPoint>? pointReader = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _pointReader = pointReader ?? ReadPoint;
        _callback = HookCallback;
    }

    public event EventHandler<ScreenPoint>? MouseUp;

    public void Start() => _dispatcher.Invoke(StartCore);

    public void Stop() => _dispatcher.Invoke(StopCore);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            StopCore();
            _disposed = true;
        });
    }

    private void StartCore()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hook != 0)
        {
            return;
        }

        _hook = _native.SetHook(_callback);
        if (_hook == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private void StopCore()
    {
        if (_hook == 0)
        {
            return;
        }

        _native.Unhook(_hook);
        _hook = 0;
    }

    private nint HookCallback(int code, nuint message, nint data)
    {
        try
        {
            if (code >= 0)
            {
                TrackMouseGesture(message, data);
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or
            ObjectDisposedException or TaskCanceledException)
        {
            // Native callbacks must not leak managed dispatch or marshalling failures.
        }

        return _native.CallNext(_hook, code, message, data);
    }

    private void TrackMouseGesture(nuint message, nint data)
    {
        if (message == NativeMethods.WmLeftButtonDown)
        {
            var mouse = Marshal.PtrToStructure<LowLevelMouseData>(data);
            _leftButtonDownPoint = mouse.Point;
            _dragDetected = false;
            return;
        }

        if (message == NativeMethods.WmMouseMove && _leftButtonDownPoint is { } down)
        {
            var current = Marshal.PtrToStructure<LowLevelMouseData>(data).Point;
            _dragDetected |= IsDrag(down, current);
            return;
        }

        if (message != NativeMethods.WmLeftButtonUp)
        {
            return;
        }

        var mouseUp = Marshal.PtrToStructure<LowLevelMouseData>(data);
        var dragged = _dragDetected ||
            (_leftButtonDownPoint is { } origin && IsDrag(origin, mouseUp.Point));
        var doubleClicked = IsSecondClick(mouseUp.Point, mouseUp.Time);

        _leftButtonDownPoint = null;
        _dragDetected = false;
        _lastClickUpPoint = mouseUp.Point;
        _lastClickUpTime = mouseUp.Time;

        if (!dragged && !doubleClicked)
        {
            return;
        }

        var point = _pointReader(data);
        _dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(() => MouseUp?.Invoke(this, point)));
    }

    private bool IsSecondClick(NativePoint point, uint time)
    {
        if (_lastClickUpPoint is not { } previous)
        {
            return false;
        }

        // Unsigned subtraction also handles the native millisecond counter
        // wrapping around after long Windows uptimes.
        return time - _lastClickUpTime <= DoubleClickWindowMilliseconds &&
               !IsDrag(previous, point);
    }

    private static bool IsDrag(NativePoint start, NativePoint end) =>
        Math.Abs(end.X - start.X) >= DragThresholdPixels ||
        Math.Abs(end.Y - start.Y) >= DragThresholdPixels;

    private static ScreenPoint ReadPoint(nint data)
    {
        var nativePoint = Marshal.PtrToStructure<LowLevelMouseData>(data).Point;
        return new ScreenPoint(nativePoint.X, nativePoint.Y);
    }
}

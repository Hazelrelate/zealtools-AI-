using System.ComponentModel;
using System.Windows.Interop;
using SelectionAssistant.Infrastructure.Native;

namespace SelectionAssistant.Infrastructure.Triggering;

public interface IGlobalHotKeySource : IDisposable
{
    event EventHandler? Pressed;
    void Register(HotKeyGesture gesture);
    void Unregister();
}

internal interface IHotKeyNativeMethods
{
    bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey);
    bool UnregisterHotKey(nint window, int id);
}

internal sealed class HotKeyNativeMethods : IHotKeyNativeMethods
{
    public bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey) =>
        NativeMethods.RegisterHotKey(window, id, modifiers, virtualKey);

    public bool UnregisterHotKey(nint window, int id) =>
        NativeMethods.UnregisterHotKey(window, id);
}

public sealed class HotKeyRegistrationException : InvalidOperationException
{
    public HotKeyRegistrationException()
        : this("快捷键已被其他程序占用，请在设置中更换")
    {
    }

    public HotKeyRegistrationException(string message)
        : base(message)
    {
    }

    public HotKeyRegistrationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed class GlobalHotKeyService : IGlobalHotKeySource
{
    internal const int HotKeyId = 0x5341;
    private readonly HwndSource _source;
    private readonly IHotKeyNativeMethods _native;
    private readonly bool _ownsSource;
    private bool _registered;
    private bool _disposed;
    private HotKeyGesture? _currentGesture;

    public GlobalHotKeyService()
        : this(CreateHiddenSource(), new HotKeyNativeMethods(), ownsSource: true)
    {
    }

    public GlobalHotKeyService(HwndSource source)
        : this(source, new HotKeyNativeMethods(), ownsSource: false)
    {
    }

    internal GlobalHotKeyService(
        HwndSource source,
        IHotKeyNativeMethods native,
        bool ownsSource = false)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _ownsSource = ownsSource;
        _source.AddHook(WindowProcedure);
    }

    public event EventHandler? Pressed;

    public void Register(HotKeyGesture gesture) =>
        _source.Dispatcher.Invoke(() => RegisterCore(gesture));

    public void Unregister() =>
        _source.Dispatcher.Invoke(() => UnregisterCore());

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _source.Dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            UnregisterCore();
            _source.RemoveHook(WindowProcedure);
            if (_ownsSource)
            {
                _source.Dispose();
            }

            _disposed = true;
        });
    }

    private static HwndSource CreateHiddenSource() =>
        new(new HwndSourceParameters("SelectionAssistant.GlobalHotKey")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        });

    private void RegisterCore(HotKeyGesture gesture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var previousGesture = _registered ? _currentGesture : null;
        UnregisterCore(clearGesture: false);
        if (!_native.RegisterHotKey(
                _source.Handle,
                HotKeyId,
                (uint)gesture.Modifiers,
                gesture.VirtualKey))
        {
            if (previousGesture is { } previous &&
                _native.RegisterHotKey(
                    _source.Handle,
                    HotKeyId,
                    (uint)previous.Modifiers,
                    previous.VirtualKey))
            {
                _registered = true;
                _currentGesture = previous;
            }
            else
            {
                _currentGesture = null;
            }

            throw new HotKeyRegistrationException();
        }

        _registered = true;
        _currentGesture = gesture;
    }

    private void UnregisterCore(bool clearGesture = true)
    {
        if (!_registered)
        {
            if (clearGesture)
            {
                _currentGesture = null;
            }

            return;
        }

        _native.UnregisterHotKey(_source.Handle, HotKeyId);
        _registered = false;
        if (clearGesture)
        {
            _currentGesture = null;
        }
    }

    private nint WindowProcedure(
        nint window,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (_registered && message == NativeMethods.WmHotKey && wParam == HotKeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }

        return 0;
    }
}

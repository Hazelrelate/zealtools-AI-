using SelectionAssistant.Core.Windows;
using System.Windows;
using System.Windows.Threading;
using System.Runtime.InteropServices;

namespace SelectionAssistant.Infrastructure.Selection;

internal interface IClipboardApi
{
    IDataObject? GetDataObject();
    void SetDataObject(object data, bool copy);
    string? GetUnicodeText();
    void SetText(string text);
}

internal sealed class SystemClipboardApi : IClipboardApi
{
    public IDataObject? GetDataObject() => Clipboard.GetDataObject();
    public void SetDataObject(object data, bool copy) => Clipboard.SetDataObject(data, copy);
    public string? GetUnicodeText() => Clipboard.ContainsText(TextDataFormat.UnicodeText)
        ? Clipboard.GetText(TextDataFormat.UnicodeText)
        : null;
    public void SetText(string text) => Clipboard.SetText(text, TextDataFormat.UnicodeText);
}

internal interface IClipboardRetryDelay
{
    void Sleep(TimeSpan delay);
}

internal sealed class ThreadClipboardRetryDelay : IClipboardRetryDelay
{
    public void Sleep(TimeSpan delay) => Thread.Sleep(delay);
}

public sealed class ClipboardService : IClipboardService, IDisposable
{
    private const int ClipboardCannotOpen = unchecked((int)0x800401D0);
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400),
        TimeSpan.FromMilliseconds(800),
        TimeSpan.FromMilliseconds(1200)
    ];
    private readonly IClipboardApi _api;
    private readonly Action<string, string> _diagnostic;
    private readonly IClipboardRetryDelay _retryDelay;
    private readonly Thread _thread;
    private readonly Dispatcher _dispatcher;
    private int _disposed;

    public ClipboardService()
        : this(new SystemClipboardApi(), null, new ThreadClipboardRetryDelay())
    {
    }

    internal ClipboardService(IClipboardApi api, Action<string, string>? diagnostic)
        : this(api, diagnostic, new ThreadClipboardRetryDelay())
    {
    }

    internal ClipboardService(
        IClipboardApi api,
        Action<string, string>? diagnostic,
        IClipboardRetryDelay retryDelay)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(retryDelay);
        _api = api;
        _diagnostic = diagnostic ?? ((_, _) => { });
        _retryDelay = retryDelay;

        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "SelectionAssistant Clipboard STA"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    internal int DispatcherThreadId => _thread.ManagedThreadId;

    public IClipboardSnapshot CaptureSnapshot() => Invoke(CaptureSnapshotCore);

    private IClipboardSnapshot CaptureSnapshotCore()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var snapshot = ClipboardSnapshot.Capture(
                    InvokeClipboard(_api.GetDataObject),
                    _diagnostic,
                    captured => Invoke(() => InvokeClipboard(() => _api.SetDataObject(captured.CreateDataObject(), copy: true))));
                return snapshot.IsComplete ? snapshot : throw new ClipboardAccessException();
            }
            catch (ClipboardSnapshotException exception) when (
                exception.InnerException is InvalidDataException or COMException &&
                attempt < RetryDelays.Length)
            {
                // Some clipboard owners expose a format before its delayed
                // payload is ready. Re-open the data object instead of treating
                // that transient state as permanent data loss.
                _retryDelay.Sleep(RetryDelays[attempt]);
            }
        }
    }

    public string? GetUnicodeText() => Invoke(() => InvokeClipboard(_api.GetUnicodeText));

    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Invoke(() => InvokeClipboard(() => _api.SetText(text)));
    }

    internal void SetDataObject(object data, bool copy)
    {
        ArgumentNullException.ThrowIfNull(data);
        Invoke(() => InvokeClipboard(() => _api.SetDataObject(data, copy)));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            return;
        }

        if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.Invoke(() => _dispatcher.BeginInvokeShutdown(DispatcherPriority.Send));
        }
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private T Invoke<T>(Func<T> action)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            throw new InvalidOperationException("The clipboard STA dispatcher is not available.");
        }
        return _dispatcher.CheckAccess() ? action() : _dispatcher.Invoke(action);
    }

    private void Invoke(Action action) => Invoke(() =>
    {
        action();
        return true;
    });

    private T InvokeClipboard<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (COMException exception) when (
                exception.ErrorCode == ClipboardCannotOpen &&
                attempt < RetryDelays.Length)
            {
                _retryDelay.Sleep(RetryDelays[attempt]);
            }
        }
    }

    private void InvokeClipboard(Action action) => InvokeClipboard(() =>
    {
        action();
        return true;
    });
}

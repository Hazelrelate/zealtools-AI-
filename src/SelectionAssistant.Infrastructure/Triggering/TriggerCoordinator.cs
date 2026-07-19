using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Windows;

namespace SelectionAssistant.Infrastructure.Triggering;

public sealed class TriggerCoordinator : ITriggerService
{
    private static readonly TimeSpan MouseDebounce = TimeSpan.FromMilliseconds(300);
    private readonly IGlobalHotKeySource _hotKey;
    private readonly IMouseUpSource _mouse;
    private readonly IForegroundWindowService _foreground;
    private readonly TimeProvider _timeProvider;
    private readonly string _applicationProcessName;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<NativeWindowHandle, long> _lastMouseTriggerByWindow = [];
    private AppSettings _settings = AppSettings.CreateDefault() with { Enabled = false };
    private HashSet<string> _allowlist = new(StringComparer.OrdinalIgnoreCase);
    private bool _started;
    private bool _disposed;

    public TriggerCoordinator(
        IGlobalHotKeySource hotKey,
        IMouseUpSource mouse,
        IForegroundWindowService foreground,
        TimeProvider timeProvider,
        string applicationProcessName,
        Dispatcher dispatcher)
    {
        _hotKey = hotKey ?? throw new ArgumentNullException(nameof(hotKey));
        _mouse = mouse ?? throw new ArgumentNullException(nameof(mouse));
        _foreground = foreground ?? throw new ArgumentNullException(nameof(foreground));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _applicationProcessName = NormalizeProcessName(applicationProcessName);
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _hotKey.Pressed += OnHotKeyPressed;
        _mouse.MouseUp += OnMouseUp;
    }

    public event EventHandler<TriggerContext>? Triggered;

    public void Start(AppSettings settings) =>
        _dispatcher.Invoke(() => StartCore(settings));

    public void Reconfigure(AppSettings settings) =>
        _dispatcher.Invoke(() => ReconfigureCore(settings));

    public void Stop() => _dispatcher.Invoke(StopCore);

    public void ObserveMouseUp(TriggerContext context) =>
        RunOnDispatcher(() => EvaluateMouseContext(context));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.Invoke(() =>
        {
            if (_disposed)
            {
                return;
            }

            StopCore();
            _hotKey.Pressed -= OnHotKeyPressed;
            _mouse.MouseUp -= OnMouseUp;
            _hotKey.Dispose();
            _mouse.Dispose();
            _disposed = true;
        });
    }

    private void StartCore(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            ReconfigureCore(settings);
            return;
        }

        try
        {
            StartSources(settings);
            CommitSettings(settings);
            _started = true;
        }
        catch
        {
            StopSources();
            throw;
        }
    }

    private void ReconfigureCore(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started)
        {
            StartCore(settings);
            return;
        }

        // Parse before disturbing the working configuration.
        _ = settings.Enabled ? HotKeyGesture.Parse(settings.HotKey) : default;
        var previousSettings = _settings;
        StopSources();
        try
        {
            StartSources(settings);
            CommitSettings(settings);
        }
        catch (Exception applyException)
        {
            StopSources();
            try
            {
                StartSources(previousSettings);
                CommitSettings(previousSettings);
            }
            catch (Exception rollbackException)
            {
                _started = false;
                throw new InvalidOperationException(
                    "无法恢复原触发配置",
                    new AggregateException(applyException, rollbackException));
            }

            ExceptionDispatchInfo.Capture(applyException).Throw();
        }
    }

    private void StartSources(AppSettings settings)
    {
        if (!settings.Enabled)
        {
            return;
        }

        _hotKey.Register(HotKeyGesture.Parse(settings.HotKey));
        if (!settings.AutoPopupEnabled)
        {
            return;
        }

        try
        {
            _mouse.Start();
        }
        catch
        {
            _hotKey.Unregister();
            throw;
        }
    }

    private void CommitSettings(AppSettings settings)
    {
        _settings = settings;
        _allowlist = settings.AutoPopupProcesses
            .Select(NormalizeProcessName)
            .Where(name => name.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _lastMouseTriggerByWindow.Clear();
    }

    private void StopCore()
    {
        if (!_started)
        {
            return;
        }

        StopSources();
        _started = false;
        _lastMouseTriggerByWindow.Clear();
    }

    private void StopSources()
    {
        _hotKey.Unregister();
        _mouse.Stop();
    }

    private void OnHotKeyPressed(object? sender, EventArgs eventArgs) =>
        RunOnDispatcher(ObserveHotKeyCore);

    private void OnMouseUp(object? sender, ScreenPoint point) =>
        RunOnDispatcher(() =>
        {
            var foreground = _foreground.GetForegroundWindowSnapshot();
            if (foreground is null)
            {
                return;
            }

            EvaluateMouseContext(new TriggerContext(
                foreground.Window,
                foreground.ProcessName,
                foreground.ProcessId,
                foreground.ThreadId,
                point,
                TriggerCause.MouseUp));
        });

    private void ObserveHotKeyCore()
    {
        if (!_started || !_settings.Enabled)
        {
            return;
        }

        var foreground = _foreground.GetForegroundWindowSnapshot();
        var cursor = _foreground.GetCursorPosition();
        if (foreground is null || cursor is null)
        {
            return;
        }

        Triggered?.Invoke(this, new TriggerContext(
            foreground.Window,
            foreground.ProcessName,
            foreground.ProcessId,
            foreground.ThreadId,
            cursor.Value,
            TriggerCause.HotKey));
    }

    private void EvaluateMouseContext(TriggerContext context)
    {
        if (!_started || !_settings.Enabled || !_settings.AutoPopupEnabled)
        {
            return;
        }

        var processName = NormalizeProcessName(context.ProcessName);
        // An empty list means "all applications". Requiring users to discover
        // and type a process name made a fresh install look completely inert.
        // A non-empty list still acts as an opt-in filter for users who want to
        // limit automatic popups to a few applications.
        if (processName.Equals(_applicationProcessName, StringComparison.OrdinalIgnoreCase) ||
            (_allowlist.Count > 0 && !_allowlist.Contains(processName)))
        {
            return;
        }

        var now = _timeProvider.GetTimestamp();
        if (_lastMouseTriggerByWindow.TryGetValue(context.Window, out var previous) &&
            _timeProvider.GetElapsedTime(previous, now) < MouseDebounce)
        {
            return;
        }

        _lastMouseTriggerByWindow[context.Window] = now;
        Triggered?.Invoke(this, context with { ProcessName = processName, Cause = TriggerCause.MouseUp });
    }

    private void RunOnDispatcher(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Input, action);
    }

    private static string NormalizeProcessName(string value) =>
        Path.GetFileNameWithoutExtension(value.Trim());
}

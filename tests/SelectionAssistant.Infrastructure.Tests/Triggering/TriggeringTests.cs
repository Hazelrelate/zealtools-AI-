using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Triggering;

namespace SelectionAssistant.Infrastructure.Tests.Triggering;

[TestClass]
public sealed partial class TriggeringTests
{
    [TestMethod]
    public void ParseDefaultHotKey_ReturnsCtrlAltQ()
    {
        var gesture = HotKeyGesture.Parse("Ctrl+Alt+Q");

        Assert.AreEqual(HotKeyModifiers.Control | HotKeyModifiers.Alt, gesture.Modifiers);
        Assert.AreEqual(0x51u, gesture.VirtualKey);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("Ctrl+Ctrl+Q")]
    [DataRow("Ctrl+Q+R")]
    [DataRow("Ctrl+NoSuchKey")]
    public void ParseInvalidHotKey_ThrowsFormatException(string value) =>
        Assert.ThrowsExactly<FormatException>(() => HotKeyGesture.Parse(value));

    [TestMethod]
    public async Task RegisterConflict_ReconfigureAndDispose_HaveExpectedLifecycle()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            using var source = CreateSource();
            var native = new FakeHotKeyNative();
            using var service = new GlobalHotKeyService(source, native);

            service.Register(HotKeyGesture.Parse("Ctrl+Alt+Q"));
            service.Register(HotKeyGesture.Parse("Ctrl+Alt+F12"));
            Assert.AreEqual(2, native.RegisterCalls);
            Assert.AreEqual(1, native.UnregisterCalls);
            Assert.IsTrue(native.Ids.All(id => id == 0x5341));

            native.RegisterResults.Enqueue(false);
            native.RegisterResults.Enqueue(true);
            var error = Assert.ThrowsExactly<HotKeyRegistrationException>(
                () => service.Register(HotKeyGesture.Parse("Ctrl+Alt+Q")));
            Assert.AreEqual("快捷键已被其他程序占用，请在设置中更换", error.Message);
            Assert.AreEqual(2, native.UnregisterCalls);
            Assert.AreEqual(4, native.RegisterCalls);
            Assert.AreEqual(0x7Bu, native.RegisteredVirtualKeys[^1]);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task DisposeRegisteredHotKey_UnregistersFixedId()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            using var source = CreateSource();
            var native = new FakeHotKeyNative();
            var service = new GlobalHotKeyService(source, native);
            service.Register(HotKeyGesture.Parse("Ctrl+Alt+Q"));

            service.Dispose();

            Assert.AreEqual(1, native.UnregisterCalls);
            Assert.AreEqual(0x5341, native.Ids[^1]);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task HiddenHwndSource_ReceivesWmHotKey_AndUnregisterStopsEvents()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            using var source = CreateSource();
            using var service = new GlobalHotKeyService(source);
            var count = 0;
            service.Pressed += (_, _) => count++;
            service.Register(HotKeyGesture.Parse("Ctrl+Alt+F12"));

            SendMessage(source.Handle, 0x0312, 0x5341, 0);
            Assert.AreEqual(1, count);
            service.Unregister();
            SendMessage(source.Handle, 0x0312, 0x5341, 0);
            Assert.AreEqual(1, count);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task MouseCallback_PostsPointToDispatcher_AndImmediatelyCallsNext()
    {
        await DispatcherTest.RunAsync(async dispatcher =>
        {
            var native = new FakeMouseNative();
            using var hook = new MouseSelectionHook(dispatcher, native);
            var completion = new TaskCompletionSource<(ScreenPoint Point, bool OnDispatcher)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            hook.MouseUp += (_, point) => completion.TrySetResult((point, dispatcher.CheckAccess()));
            hook.Start();

            var callback = native.Callback ?? throw new AssertFailedException("Hook callback was not installed.");
            var data = new LowLevelMouseData(new NativePoint(10, 20), 0, 0, 100, 0);
            var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<LowLevelMouseData>());
            try
            {
                Marshal.StructureToPtr(data, pointer, false);
                using var returned = new ManualResetEventSlim();
                var thread = new Thread(() =>
                {
                    callback(0, 0x0201, pointer);
                    Marshal.StructureToPtr(
                        data with { Point = new NativePoint(20, 30), Time = 130 },
                        pointer,
                        false);
                    callback(0, 0x0202, pointer);
                    returned.Set();
                });
                thread.Start();
                Assert.IsTrue(returned.Wait(TimeSpan.FromSeconds(2)));
                Assert.AreEqual(2, native.CallNextCalls);
                Assert.IsFalse(completion.Task.IsCompleted);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }

            var observed = await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(new ScreenPoint(20, 30), observed.Point);
            Assert.IsTrue(observed.OnDispatcher);
            hook.Dispose();
            Assert.AreEqual(1, native.UnhookCalls);
        });
    }

    [TestMethod]
    public async Task MouseCallback_WhenPointReadFails_StillCallsNextWithoutEscaping()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var native = new FakeMouseNative();
            using var hook = new MouseSelectionHook(
                dispatcher,
                native,
                _ => throw new InvalidOperationException("fixture failure"));
            hook.Start();

            var callback = native.Callback ?? throw new AssertFailedException("Hook callback was not installed.");
            var data = new LowLevelMouseData(new NativePoint(10, 20), 0, 0, 100, 0);
            var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<LowLevelMouseData>());
            try
            {
                Marshal.StructureToPtr(data, pointer, false);
                callback(0, 0x0201, pointer);
                Marshal.StructureToPtr(
                    data with { Point = new NativePoint(20, 30), Time = 130 },
                    pointer,
                    false);
                callback(0, 0x0202, pointer);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }

            Assert.AreEqual(2, native.CallNextCalls);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task MouseCallback_PlainClick_DoesNotRaiseSelectionGesture()
    {
        await DispatcherTest.RunAsync(async dispatcher =>
        {
            var native = new FakeMouseNative();
            using var hook = new MouseSelectionHook(dispatcher, native);
            var raised = 0;
            hook.MouseUp += (_, _) => raised++;
            hook.Start();

            var callback = native.Callback ?? throw new AssertFailedException("Hook callback was not installed.");
            var data = new LowLevelMouseData(new NativePoint(10, 20), 0, 0, 100, 0);
            var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<LowLevelMouseData>());
            try
            {
                Marshal.StructureToPtr(data, pointer, false);
                callback(0, 0x0201, pointer);
                Marshal.StructureToPtr(data with { Time = 120 }, pointer, false);
                callback(0, 0x0202, pointer);
                await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }

            Assert.AreEqual(0, raised);
            Assert.AreEqual(2, native.CallNextCalls);
        });
    }

    [TestMethod]
    public async Task MouseRules_ApplyAllowlistSelfExclusionAndPerWindowDebounce()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var hotKey = new FakeHotKeySource();
            var mouse = new FakeMouseSource();
            var windows = new FakeForegroundWindowService();
            var clock = new FakeTimeProvider();
            using var coordinator = new TriggerCoordinator(
                hotKey, mouse, windows, clock, "SelectionAssistant", dispatcher);
            var emitted = new List<TriggerContext>();
            coordinator.Triggered += (_, context) => emitted.Add(context);
            coordinator.Start(Settings(enabled: true, autoPopup: true, "WINWORD"));

            windows.Current = new(new((nint)7), "winword", 107, 207);
            mouse.Raise(new(10, 20));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            mouse.Raise(new(11, 21));
            windows.Current = new(new((nint)8), "WINWORD", 108, 208);
            mouse.Raise(new(12, 22));
            windows.Current = new(new((nint)9), "SelectionAssistant", 109, 209);
            mouse.Raise(new(13, 23));
            windows.Current = new(new((nint)10), "notepad", 110, 210);
            mouse.Raise(new(14, 24));

            Assert.HasCount(2, emitted);
            CollectionAssert.AreEqual(
                new[] { new ScreenPoint(10, 20), new ScreenPoint(12, 22) },
                emitted.Select(x => x.MousePosition).ToArray());
            CollectionAssert.AreEqual(new uint[] { 107, 108 }, emitted.Select(x => x.ProcessId).ToArray());
            CollectionAssert.AreEqual(new uint[] { 207, 208 }, emitted.Select(x => x.ThreadId).ToArray());
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task MouseRules_EmptyAllowlist_AllowsAnyNonSelfApplication()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var mouse = new FakeMouseSource();
            var windows = new FakeForegroundWindowService
            {
                Current = new(new((nint)7), "notepad", 107, 207)
            };
            using var coordinator = new TriggerCoordinator(
                new FakeHotKeySource(), mouse, windows, TimeProvider.System, "SelectionAssistant", dispatcher);
            TriggerContext? observed = null;
            coordinator.Triggered += (_, context) => observed = context;
            coordinator.Start(Settings(enabled: true, autoPopup: true));

            mouse.Raise(new(10, 20));

            Assert.IsNotNull(observed);
            Assert.AreEqual("notepad", observed.ProcessName);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task HotKey_IgnoresAutoPopupAllowlist_AndRaisesOnDispatcher()
    {
        await DispatcherTest.RunAsync(async dispatcher =>
        {
            var hotKey = new FakeHotKeySource();
            var windows = new FakeForegroundWindowService
            {
                Current = new(new((nint)7), "notepad", 107, 207),
                Cursor = new(30, 40)
            };
            using var coordinator = new TriggerCoordinator(
                hotKey, new FakeMouseSource(), windows, TimeProvider.System, "SelectionAssistant", dispatcher);
            var completion = new TaskCompletionSource<(TriggerContext Context, bool OnDispatcher)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            coordinator.Triggered += (_, context) =>
                completion.TrySetResult((context, dispatcher.CheckAccess()));
            coordinator.Start(Settings(enabled: true, autoPopup: false));

            await Task.Run(hotKey.Raise);
            var observed = await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.AreEqual(TriggerCause.HotKey, observed.Context.Cause);
            Assert.AreEqual(new ScreenPoint(30, 40), observed.Context.MousePosition);
            Assert.AreEqual(107u, observed.Context.ProcessId);
            Assert.AreEqual(207u, observed.Context.ThreadId);
            Assert.IsTrue(observed.OnDispatcher);
        });
    }

    [TestMethod]
    public async Task Reconfigure_WhenNewHotKeyConflicts_RestoresPreviousConfiguration()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var hotKey = new FakeHotKeySource();
            var windows = new FakeForegroundWindowService
            {
                Current = new(new((nint)7), "notepad", 107, 207),
                Cursor = new(30, 40)
            };
            using var coordinator = new TriggerCoordinator(
                hotKey, new FakeMouseSource(), windows, TimeProvider.System, "SelectionAssistant", dispatcher);
            var emitted = 0;
            coordinator.Triggered += (_, _) => emitted++;
            coordinator.Start(Settings(enabled: true, autoPopup: false) with { HotKey = "Ctrl+Alt+Q" });
            hotKey.RegisterResults.Enqueue(false);

            Assert.ThrowsExactly<HotKeyRegistrationException>(() => coordinator.Reconfigure(
                Settings(enabled: true, autoPopup: false) with { HotKey = "Ctrl+Alt+F12" }));

            Assert.AreEqual(HotKeyGesture.Parse("Ctrl+Alt+Q"), hotKey.CurrentGesture);
            hotKey.Raise();
            Assert.AreEqual(1, emitted);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task Reconfigure_WhenMouseStartFails_RestoresPreviousConfiguration()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var hotKey = new FakeHotKeySource();
            var mouse = new FakeMouseSource();
            var windows = new FakeForegroundWindowService();
            using var coordinator = new TriggerCoordinator(
                hotKey, mouse, windows, TimeProvider.System, "SelectionAssistant", dispatcher);
            coordinator.Start(Settings(enabled: true, autoPopup: false) with { HotKey = "Ctrl+Alt+Q" });
            mouse.StartResults.Enqueue(false);

            Assert.ThrowsExactly<InvalidOperationException>(() => coordinator.Reconfigure(
                Settings(enabled: true, autoPopup: true, "WINWORD") with { HotKey = "Ctrl+Alt+F12" }));

            Assert.AreEqual(HotKeyGesture.Parse("Ctrl+Alt+Q"), hotKey.CurrentGesture);
            Assert.IsFalse(mouse.IsStarted);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task HotKey_WhenForegroundOrCursorCannotBeRead_DoesNotTrigger()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var hotKey = new FakeHotKeySource();
            var windows = new FakeForegroundWindowService { Current = null };
            using var coordinator = new TriggerCoordinator(
                hotKey, new FakeMouseSource(), windows, TimeProvider.System, "SelectionAssistant", dispatcher);
            var emitted = 0;
            coordinator.Triggered += (_, _) => emitted++;
            coordinator.Start(Settings(enabled: true, autoPopup: false));

            hotKey.Raise();
            windows.Current = new(new((nint)7), "notepad", 107, 207);
            windows.Cursor = null;
            hotKey.Raise();

            Assert.AreEqual(0, emitted);
            return Task.CompletedTask;
        });
    }

    [TestMethod]
    public async Task MouseUp_WhenForegroundCannotBeRead_DoesNotTrigger()
    {
        await DispatcherTest.RunAsync(dispatcher =>
        {
            var mouse = new FakeMouseSource();
            var windows = new FakeForegroundWindowService { Current = null };
            using var coordinator = new TriggerCoordinator(
                new FakeHotKeySource(), mouse, windows, TimeProvider.System, "SelectionAssistant", dispatcher);
            var emitted = 0;
            coordinator.Triggered += (_, _) => emitted++;
            coordinator.Start(Settings(enabled: true, autoPopup: true, "WINWORD"));

            mouse.Raise(new(10, 20));

            Assert.AreEqual(0, emitted);
            return Task.CompletedTask;
        });
    }

    private static AppSettings Settings(bool enabled, bool autoPopup, params string[] allow) =>
        AppSettings.CreateDefault() with
        {
            Enabled = enabled,
            AutoPopupEnabled = autoPopup,
            AutoPopupProcesses = allow
        };

    private static HwndSource CreateSource() => new(new HwndSourceParameters("SelectionAssistant.TriggerTest")
    {
        Width = 0,
        Height = 0,
        WindowStyle = 0
    });

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint window, uint message, nuint wParam, nint lParam);
}

internal sealed class FakeHotKeyNative : IHotKeyNativeMethods
{
    public Queue<bool> RegisterResults { get; } = [];
    public int RegisterCalls { get; private set; }
    public int UnregisterCalls { get; private set; }
    public List<int> Ids { get; } = [];
    public List<uint> RegisteredVirtualKeys { get; } = [];

    public bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey)
    {
        RegisterCalls++;
        Ids.Add(id);
        RegisteredVirtualKeys.Add(virtualKey);
        return RegisterResults.Count == 0 || RegisterResults.Dequeue();
    }

    public bool UnregisterHotKey(nint window, int id)
    {
        UnregisterCalls++;
        Ids.Add(id);
        return true;
    }
}

internal sealed class FakeMouseNative : IMouseHookNativeMethods
{
    public LowLevelMouseProc? Callback { get; private set; }
    public int CallNextCalls { get; private set; }
    public int UnhookCalls { get; private set; }
    public nint SetHook(LowLevelMouseProc callback)
    {
        Callback = callback;
        return (nint)1;
    }

    public bool Unhook(nint hook)
    {
        UnhookCalls++;
        return true;
    }
    public nint CallNext(nint hook, int code, nuint message, nint data)
    {
        CallNextCalls++;
        return 0;
    }
}

internal sealed class FakeHotKeySource : IGlobalHotKeySource
{
    public event EventHandler? Pressed;
    public Queue<bool> RegisterResults { get; } = [];
    public HotKeyGesture? CurrentGesture { get; private set; }
    public void Register(HotKeyGesture gesture)
    {
        if (RegisterResults.Count > 0 && !RegisterResults.Dequeue())
        {
            throw new HotKeyRegistrationException();
        }

        CurrentGesture = gesture;
    }
    public void Unregister() => CurrentGesture = null;
    public void Raise() => Pressed?.Invoke(this, EventArgs.Empty);
    public void Dispose() { }
}

internal sealed class FakeMouseSource : IMouseUpSource
{
    public event EventHandler<ScreenPoint>? MouseUp;
    public Queue<bool> StartResults { get; } = [];
    public bool IsStarted { get; private set; }
    public void Start()
    {
        if (StartResults.Count > 0 && !StartResults.Dequeue())
        {
            throw new InvalidOperationException("mouse start failed");
        }

        IsStarted = true;
    }
    public void Stop() => IsStarted = false;
    public void Raise(ScreenPoint point) => MouseUp?.Invoke(this, point);
    public void Dispose() { }
}

internal sealed class FakeForegroundWindowService : IForegroundWindowService
{
    public ForegroundWindowSnapshot? Current { get; set; } = new(new((nint)1), "WINWORD", 101, 201);
    public ScreenPoint? Cursor { get; set; } = new ScreenPoint();
    public ForegroundWindowSnapshot? GetForegroundWindowSnapshot() => Current;
    public ScreenPoint? GetCursorPosition() => Cursor;
    public Task<WindowActivationStatus> TryActivateAsync(
        NativeWindowHandle window,
        uint expectedProcessId,
        uint expectedThreadId,
        CancellationToken cancellationToken) =>
        Task.FromResult(WindowActivationStatus.Activated);
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private long _timestamp;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => _timestamp;
    public void Advance(TimeSpan value) => _timestamp += value.Ticks;
}

internal static class DispatcherTest
{
    public static Task RunAsync(Func<Dispatcher, Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await action(dispatcher);
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}

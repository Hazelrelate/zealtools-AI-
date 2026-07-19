using SelectionAssistant.App.Toolbar;
using SelectionAssistant.App.Result;
using SelectionAssistant.App.Settings;
using SelectionAssistant.App.Shell;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Infrastructure.Security;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using WpfTextBox = System.Windows.Controls.TextBox;
using WpfWindow = System.Windows.Window;

namespace SelectionAssistant.App;

public partial class App : System.Windows.Application
{
    private CompositionRoot? _composition;
    private SingleInstanceService? _singleInstance;
    private WpfWindow? _lifecycleProbe;
    private int _exitStarted;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--ui-test-toolbar", StringComparer.Ordinal))
        {
            StartToolbarTestHost(e.Args);
            return;
        }

        if (e.Args.Contains("--ui-test-result", StringComparer.Ordinal))
        {
            ResultUiTestHost.Start(this, e.Args);
            return;
        }

        if (e.Args.Contains("--ui-test-settings", StringComparer.Ordinal))
        {
            SettingsUiTestHost.Start(this);
            return;
        }

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            await StartProductionAsync(e.Args);
        }
        catch (Exception exception)
        {
            if (_composition is not null)
            {
                await _composition.LogExceptionTypeAsync("Startup", exception);
            }

            await RequestExitAsync(1);
        }
    }

    private async Task StartProductionAsync(IReadOnlyList<string> args)
    {
        var lifecycleToken = GetOptionValue(args, "--ui-test-lifecycle");
        var identity = GetInstanceIdentity(lifecycleToken);
        _singleInstance = lifecycleToken is null
            ? new SingleInstanceService()
            : new SingleInstanceService(identity);

        if (args.Contains("--delete-provider-credentials", StringComparer.Ordinal))
        {
            if (!_singleInstance.IsPrimary)
            {
                await _singleInstance.DisposeAsync();
                _singleInstance = null;
                Shutdown(2);
                return;
            }

            try
            {
                await new WindowsCredentialVault().DeleteAllAsync();
            }
            catch (Exception)
            {
                await _singleInstance.DisposeAsync();
                _singleInstance = null;
                Shutdown(1);
                return;
            }

            await _singleInstance.DisposeAsync();
            _singleInstance = null;
            Shutdown();
            return;
        }

        if (!_singleInstance.IsPrimary)
        {
            var exit = args.Contains("--exit-running-instance", StringComparer.Ordinal);
            try
            {
                await _singleInstance.SendAsync(
                    exit ? SingleInstanceCommand.Exit : SingleInstanceCommand.ShowSettings);
                await _singleInstance.DisposeAsync();
                _singleInstance = null;
                if (exit)
                {
                    await WaitForPrimaryExitAsync(lifecycleToken);
                }

                Shutdown();
            }
            catch (Exception)
            {
                if (_singleInstance is not null)
                {
                    await _singleInstance.DisposeAsync();
                }

                _singleInstance = null;
                Shutdown(1);
            }

            return;
        }

        if (args.Contains("--exit-running-instance", StringComparer.Ordinal))
        {
            await _singleInstance.DisposeAsync();
            _singleInstance = null;
            Shutdown();
            return;
        }

        _singleInstance.CommandReceived += OnSingleInstanceCommand;
        _singleInstance.StartListening();

        try
        {
            var dataDirectory = lifecycleToken is null
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SelectionAssistant")
                : GetLifecycleDataDirectory(lifecycleToken);
            _composition = await CompositionRoot.CreateAsync(
                dataDirectory,
                disableTriggers: lifecycleToken is not null);
            await Dispatcher.InvokeAsync(() =>
            {
                _composition.ExitRequested += OnCompositionExitRequested;
                SubscribeGlobalExceptions();

                if (lifecycleToken is not null)
                {
                    ShowLifecycleProbe(lifecycleToken);
                }
            });
        }
        catch (Exception exception)
        {
            if (_composition is not null)
            {
                await _composition.LogExceptionTypeAsync("Startup", exception);
            }

            await RequestExitAsync(1);
        }
    }

    private void OnSingleInstanceCommand(object? sender, SingleInstanceCommand command) =>
        _ = Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (command == SingleInstanceCommand.Exit)
            {
                await RequestExitAsync();
            }
            else if (_composition is not null)
            {
                await _composition.ShowSettingsAsync();
            }
        }));

    private void OnCompositionExitRequested(object? sender, EventArgs e) =>
        _ = RequestExitAsync();

    private async Task RequestExitAsync(int exitCode = 0)
    {
        if (Interlocked.Exchange(ref _exitStarted, 1) != 0)
        {
            return;
        }

        if (_composition is not null)
        {
            _composition.ExitRequested -= OnCompositionExitRequested;
            await _composition.DisposeAsync();
            _composition = null;
        }

        _lifecycleProbe?.Close();
        _lifecycleProbe = null;
        if (_singleInstance is not null)
        {
            _singleInstance.CommandReceived -= OnSingleInstanceCommand;
            await _singleInstance.DisposeAsync();
            _singleInstance = null;
        }

        Shutdown(exitCode);
    }

    private void SubscribeGlobalExceptions()
    {
        DispatcherUnhandledException += async (_, eventArgs) =>
        {
            if (_composition is not null)
            {
                await _composition.LogExceptionTypeAsync("Dispatcher", eventArgs.Exception);
            }

            eventArgs.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (_composition is not null && eventArgs.ExceptionObject is Exception exception)
            {
                _ = _composition.LogExceptionTypeAsync("AppDomain", exception);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            if (_composition is not null)
            {
                _ = _composition.LogExceptionTypeAsync("TaskScheduler", eventArgs.Exception);
            }

            eventArgs.SetObserved();
        };
    }

    private void ShowLifecycleProbe(string token)
    {
        var trayVisible = _composition?.Tray.IsVisible == true;
        _lifecycleProbe = new WpfWindow
        {
            Title = $"SelectionAssistant.Lifecycle.{token}.TrayVisible={trayVisible}",
            Width = 260,
            Height = 90,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = "生命周期测试探针",
        };
        AutomationProperties.SetAutomationId(_lifecycleProbe, "LifecycleProbe");
        AutomationProperties.SetItemStatus(
            _lifecycleProbe,
            $"TrayVisible={trayVisible}");
        _lifecycleProbe.Show();
    }

    private static async Task WaitForPrimaryExitAsync(string? lifecycleToken)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            var probe = lifecycleToken is null
                ? new SingleInstanceService()
                : new SingleInstanceService(GetInstanceIdentity(lifecycleToken));
            await using (probe)
            {
                if (probe.IsPrimary)
                {
                    return;
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("等待主实例退出超时。");
    }

    private static string GetInstanceIdentity(string? lifecycleToken)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ??
            throw new InvalidOperationException("无法确定当前 Windows 用户。");
        return lifecycleToken is null ? sid : $"{sid}-test-{NormalizeToken(lifecycleToken)}";
    }

    private static string GetLifecycleDataDirectory(string token) =>
        Path.GetFullPath(Path.Combine(
            Path.GetTempPath(),
            "SelectionAssistant.Tests",
            NormalizeToken(token)));

    private static string NormalizeToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token) ||
            token.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            throw new ArgumentException("测试实例标识无效。", nameof(token));
        }

        return token;
    }

    private static string? GetOptionValue(IReadOnlyList<string> args, string option)
    {
        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], option, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private void StartToolbarTestHost(IReadOnlyList<string> args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var keepAliveAfterToolbarClose = args.Contains(
            "--ui-test-toolbar-keep-alive-after-close",
            StringComparer.Ordinal);
        var closeToolbarWhenMenuOpens = args.Contains(
            "--ui-test-toolbar-close-when-menu-opens",
            StringComparer.Ordinal);

        var sourceTextBox = new WpfTextBox
        {
            Text = "保持焦点的来源文本",
            Margin = new Thickness(24),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(sourceTextBox, "ToolbarSourceTextBox");

        var sourceWindow = new WpfWindow
        {
            Title = "工具栏测试来源",
            Width = 420,
            Height = 160,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = sourceTextBox,
        };
        AutomationProperties.SetAutomationId(sourceWindow, "ToolbarSourceWindow");
        MainWindow = sourceWindow;
        sourceWindow.Closed += (_, _) => Shutdown();

        sourceWindow.Loaded += (_, _) =>
        {
            _ = sourceTextBox.Focus();
            _ = sourceWindow.Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                () =>
                {
                    var toolbar = new ToolbarWindow(
                        new ToolbarViewModel(
                            SkillRegistry.CreateDefault(),
                            ["默认模型", "快速模型"],
                            "默认模型"),
                        installLowLevelMouseHook: !args.Contains(
                            "--ui-test-toolbar-disable-mouse-hook",
                            StringComparer.Ordinal));
                    if (closeToolbarWhenMenuOpens)
                    {
                        toolbar.ActionMenuOpened += (_, _) =>
                        {
                            var closeTimer = new DispatcherTimer(
                                DispatcherPriority.Send,
                                sourceWindow.Dispatcher)
                            {
                                Interval = TimeSpan.FromMilliseconds(250),
                            };
                            closeTimer.Tick += (_, _) =>
                            {
                                closeTimer.Stop();
                                toolbar.CloseToolbar();
                            };
                            closeTimer.Start();
                        };
                    }
                    toolbar.Closed += (_, _) =>
                    {
                        if (!keepAliveAfterToolbarClose)
                        {
                            sourceWindow.Close();
                        }
                    };
                    toolbar.ShowAt(new ScreenPoint(800, 400));
                });
        };

        sourceWindow.Show();
        _ = sourceWindow.Activate();
    }
}

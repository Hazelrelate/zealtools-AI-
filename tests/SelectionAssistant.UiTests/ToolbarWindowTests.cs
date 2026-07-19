using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using SelectionAssistant.App.Toolbar;
using SelectionAssistant.Core.Skills;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SelectionAssistant.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class ToolbarWindowTests
{
    private const int ExtendedStyleIndex = -20;
    private const long ToolWindowStyle = 0x00000080L;
    private const long NoActivateStyle = 0x08000000L;
    private const int HotKeyMessage = 0x0312;
    private const int EscapeHotKeyId = 0x5341;
    private static readonly string[] ExpectedPrimarySkills = ["解释", "翻译", "总结", "润色", "扩写"];
    private static readonly string[] ExpectedOverflowSkills = ["反驳", "自由提问"];
    private static readonly string[] ExpectedMenuItems =
        ["解释", "翻译", "总结", "润色", "扩写", "反驳", "自由提问", "会话模型", "技能管理", "设置"];

    [TestMethod]
    public void ViewModel_UsesStrictFivePlusOverflowAndRoutesActionsOnlyAsEvents()
    {
        var viewModel = new ToolbarViewModel(
            SkillRegistry.CreateDefault(),
            ["模型 A", "模型 B"],
            "模型 A");
        SkillDefinition? chosen = null;
        var freeQuestionCount = 0;
        string? switchedProvider = null;
        var settingsCount = 0;

        viewModel.SkillChosen += (_, skill) => chosen = skill;
        viewModel.FreeQuestionChosen += (_, _) => freeQuestionCount++;
        viewModel.ProviderSwitchRequested += (_, args) => switchedProvider = args.ProviderName;
        viewModel.SettingsRequested += (_, _) => settingsCount++;

        CollectionAssert.AreEqual(
            ExpectedPrimarySkills,
            viewModel.PrimarySkills.Select(skill => skill.Name).ToArray());
        CollectionAssert.AreEqual(
            ExpectedOverflowSkills,
            viewModel.OverflowSkills.Select(skill => skill.Name).ToArray());
        CollectionAssert.AreEqual(
            ExpectedPrimarySkills.Concat(ExpectedOverflowSkills).ToArray(),
            viewModel.AllSkills.Select(skill => skill.Name).ToArray());

        viewModel.ChooseSkillCommand.Execute(viewModel.PrimarySkills[0]);
        viewModel.ChooseSkillCommand.Execute(viewModel.OverflowSkills[1]);
        viewModel.SwitchProviderCommand.Execute("模型 B");
        viewModel.RequestSettingsCommand.Execute(null);

        Assert.AreEqual("解释", chosen?.Name);
        Assert.AreEqual(1, freeQuestionCount);
        Assert.AreEqual("模型 B", switchedProvider);
        Assert.AreEqual(1, settingsCount);
    }

    [TestMethod]
    public void DedicatedHost_ShowsFocusSafeIndicatorWithActionMenu_AndEscLeavesNoProcess()
    {
        StopDedicatedTestHosts();
        using var process = StartToolbarHost();

        try
        {
            using var automation = new UIA3Automation();
            var sourceHandle = WaitForWindow(process.Id, "工具栏测试来源");
            var toolbarHandle = WaitForWindow(process.Id, "选择工具栏");
            var sourceWindow = automation.FromHandle(sourceHandle);
            var toolbar = automation.FromHandle(toolbarHandle);
            Thread.Sleep(200);
            Assert.IsTrue(GetWindowRect(toolbarHandle, out var toolbarBounds));
            var targetDpi = GetDpiForWindow(toolbarHandle);
            var callerDpi = GetDpiForSystem();
            var virtualAnchorX = (int)Math.Round(800d * callerDpi / targetDpi);
            var virtualAnchorY = (int)Math.Round(400d * callerDpi / targetDpi);
            var expectedGap = (int)Math.Round(6d * callerDpi / targetDpi);
            var expectedSize = (int)Math.Round(40d * callerDpi / 96d);
            var horizontalGap = toolbarBounds.Left >= virtualAnchorX
                ? toolbarBounds.Left - virtualAnchorX
                : virtualAnchorX - toolbarBounds.Right;
            var verticalGap = toolbarBounds.Top >= virtualAnchorY
                ? toolbarBounds.Top - virtualAnchorY
                : virtualAnchorY - toolbarBounds.Bottom;
            Assert.AreEqual(expectedGap, horizontalGap);
            Assert.AreEqual(expectedGap, verticalGap);
            Assert.AreEqual(expectedSize, toolbarBounds.Right - toolbarBounds.Left);
            Assert.AreEqual(expectedSize, toolbarBounds.Bottom - toolbarBounds.Top);
            var sourceText = WaitForElement(
                () => sourceWindow.FindFirstDescendant(
                    condition => condition.ByAutomationId("ToolbarSourceTextBox")),
                "来源输入框");
            var indicator = toolbar.FindFirstDescendant(
                condition => condition.ByAutomationId("SelectionIndicatorButton"));
            Assert.IsNotNull(indicator);
            Assert.AreEqual("AI 划词助手", indicator.Name);
            Assert.IsTrue(sourceText.Properties.HasKeyboardFocus.Value);
            Assert.AreNotEqual(toolbarHandle, GetForegroundWindow());

            var extendedStyle = GetWindowLongPtr(
                toolbarHandle,
                ExtendedStyleIndex).ToInt64();
            Assert.AreNotEqual(0L, extendedStyle & ToolWindowStyle);
            Assert.AreNotEqual(0L, extendedStyle & NoActivateStyle);

            indicator.AsButton().Invoke();
            var menu = WaitForElement(
                () => FindVisibleMenu(automation, process.Id, sourceHandle, toolbarHandle),
                "更多菜单");
            var menuItems = menu.FindAllChildren(
                condition => condition.ByControlType(ControlType.MenuItem));
            CollectionAssert.AreEqual(
                ExpectedMenuItems,
                menuItems.Select(item => item.Name).ToArray());

            Assert.IsTrue(PostMessage(
                toolbarHandle,
                HotKeyMessage,
                EscapeHotKeyId,
                0));
            Assert.IsTrue(process.WaitForExit(5_000), "Esc 后专用测试宿主未退出。");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                Assert.IsTrue(process.WaitForExit(5_000), "测试清理未能终止专用宿主。");
            }

            StopDedicatedTestHosts();
            var remainingHosts = GetDedicatedTestHosts();
            try
            {
                Assert.HasCount(0, remainingHosts, "UI 测试结束后仍有专用宿主残留。");
            }
            finally
            {
                remainingHosts.ForEach(host => host.Dispose());
            }
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DedicatedHost_ClickingOutsideOpenMenu_ClosesToolbarAndLeavesNoProcess(
        bool disableLowLevelMouseHook)
    {
        StopDedicatedTestHosts();
        using var process = StartToolbarHost(disableLowLevelMouseHook);

        try
        {
            using var automation = new UIA3Automation();
            var sourceHandle = WaitForWindow(process.Id, "工具栏测试来源");
            var toolbarHandle = WaitForWindow(process.Id, "选择工具栏");
            var sourceText = WaitForElement(
                () => automation.FromHandle(sourceHandle).FindFirstDescendant(
                    condition => condition.ByAutomationId("ToolbarSourceTextBox")),
                "来源输入框");
            var indicator = WaitForElement(
                () => automation.FromHandle(toolbarHandle).FindFirstDescendant(
                    condition => condition.ByAutomationId("SelectionIndicatorButton")),
                "AI 按钮");

            indicator.AsButton().Invoke();
            _ = WaitForElement(
                () => FindVisibleMenu(automation, process.Id, sourceHandle, toolbarHandle),
                "动作菜单");

            sourceText.Click();

            Assert.IsTrue(process.WaitForExit(5_000), "点击浮层外部后专用测试宿主未退出。");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                Assert.IsTrue(process.WaitForExit(5_000), "测试清理未能终止专用宿主。");
            }

            StopDedicatedTestHosts();
        }
    }

    [TestMethod]
    public void DedicatedHost_HoverMenuOutsideClick_LeavesNoOrphanPopup()
    {
        StopDedicatedTestHosts();
        using var process = StartToolbarHost(
            keepAliveAfterToolbarClose: true,
            closeToolbarWhenMenuOpens: true);

        try
        {
            using var automation = new UIA3Automation();
            var sourceHandle = WaitForWindow(process.Id, "工具栏测试来源");
            var toolbarHandle = WaitForWindow(process.Id, "选择工具栏");
            var sourceWindow = automation.FromHandle(sourceHandle);
            var indicator = WaitForElement(
                () => automation.FromHandle(toolbarHandle).FindFirstDescendant(
                    condition => condition.ByAutomationId("SelectionIndicatorButton")),
                "AI 按钮");

            var indicatorBounds = indicator.BoundingRectangle;
            Assert.IsTrue(SetCursorPos(
                indicatorBounds.Left + (indicatorBounds.Width / 2),
                indicatorBounds.Top + (indicatorBounds.Height / 2)));
            _ = WaitForElement(
                () => FindVisibleMenu(automation, process.Id, sourceHandle, toolbarHandle),
                "悬停动作菜单");

            WaitUntil(
                () => FindWindow(process.Id, "选择工具栏") == 0,
                "工具栏窗口关闭");
            WaitUntil(
                () => FindVisibleMenu(automation, process.Id, sourceHandle, toolbarHandle) is null,
                "悬停菜单关闭");
            Assert.IsFalse(process.HasExited, "验证孤儿菜单时测试宿主不应提前退出。");

            sourceWindow.AsWindow().Close();
            Assert.IsTrue(process.WaitForExit(5_000), "关闭来源窗口后测试宿主未退出。");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                Assert.IsTrue(process.WaitForExit(5_000), "测试清理未能终止专用宿主。");
            }

            StopDedicatedTestHosts();
        }
    }

    private static Process StartToolbarHost(
        bool disableLowLevelMouseHook = false,
        bool keepAliveAfterToolbarClose = false,
        bool closeToolbarWhenMenuOpens = false)
    {
        var executable = GetToolbarHostExecutable();
        Assert.IsTrue(File.Exists(executable), $"未找到工具栏测试宿主：{executable}");

        var arguments = new List<string> { "--ui-test-toolbar" };
        if (disableLowLevelMouseHook)
        {
            arguments.Add("--ui-test-toolbar-disable-mouse-hook");
        }
        if (keepAliveAfterToolbarClose)
        {
            arguments.Add("--ui-test-toolbar-keep-alive-after-close");
        }
        if (closeToolbarWhenMenuOpens)
        {
            arguments.Add("--ui-test-toolbar-close-when-menu-opens");
        }

        return Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = string.Join(' ', arguments),
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("无法启动工具栏测试宿主。");
    }

    private static string GetToolbarHostExecutable() =>
        TestApplication.ResolveExecutable();

    private static List<Process> GetDedicatedTestHosts()
    {
        var executable = GetToolbarHostExecutable();
        var matches = new List<Process>();
        foreach (var candidate in Process.GetProcessesByName(
                     Path.GetFileNameWithoutExtension(executable)))
        {
            try
            {
                if (string.Equals(
                    candidate.MainModule?.FileName,
                    executable,
                    StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(candidate);
                }
                else
                {
                    candidate.Dispose();
                }
            }
            catch (InvalidOperationException)
            {
                candidate.Dispose();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                candidate.Dispose();
            }
        }

        return matches;
    }

    private static void StopDedicatedTestHosts()
    {
        foreach (var process in GetDedicatedTestHosts())
        {
            using (process)
            {
                if (process.HasExited)
                {
                    continue;
                }

                process.Kill();
                _ = process.WaitForExit(5_000);
            }
        }
    }

    private static AutomationElement WaitForElement(
        Func<AutomationElement?> find,
        string description)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            var element = find();
            if (element is not null)
            {
                return element;
            }

            Thread.Sleep(50);
        }

        throw new AssertFailedException($"等待{description}超时。");
    }

    private static void WaitUntil(Func<bool> condition, string description)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(50);
        }

        throw new AssertFailedException($"等待{description}超时。");
    }

    private static nint WaitForWindow(int processId, string title)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            var handle = FindWindow(processId, title);
            if (handle != 0)
            {
                return handle;
            }

            Thread.Sleep(50);
        }

        throw new AssertFailedException($"等待窗口“{title}”超时。");
    }

    private static nint FindWindow(int processId, string title)
    {
        nint result = 0;
        _ = EnumWindows((window, parameter) =>
        {
            _ = parameter;
            if (GetWindowThreadProcessId(window, out var candidateProcessId) == 0)
            {
                return true;
            }
            if (candidateProcessId != processId || !IsWindowVisible(window))
            {
                return true;
            }

            var text = new StringBuilder(128);
            _ = GetWindowText(window, text, text.Capacity);
            if (string.Equals(text.ToString(), title, StringComparison.Ordinal))
            {
                result = window;
                return false;
            }

            return true;
        }, 0);
        return result;
    }

    private static AutomationElement? FindVisibleMenu(
        UIA3Automation automation,
        int processId,
        nint sourceHandle,
        nint toolbarHandle)
    {
        AutomationElement? result = null;
        _ = EnumWindows((window, parameter) =>
        {
            _ = parameter;
            if (GetWindowThreadProcessId(window, out var candidateProcessId) == 0)
            {
                return true;
            }
            if (candidateProcessId != processId ||
                window == sourceHandle ||
                window == toolbarHandle ||
                !IsWindowVisible(window))
            {
                return true;
            }

            try
            {
                var element = automation.FromHandle(window);
                result = element.ControlType == ControlType.Menu
                    ? element
                    : element.FindFirstDescendant(
                        condition => condition.ByControlType(ControlType.Menu));
                return result is null;
            }
            catch (COMException)
            {
                return true;
            }
        }, 0);
        return result;
    }

    private delegate bool EnumWindowsProcedure(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(
        nint window,
        int message,
        nint wordParameter,
        nint longParameter);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProcedure callback, nint parameter);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1838:Avoid StringBuilder parameters for P/Invokes", Justification = "This test reads short window titles synchronously and does not enable unsafe buffers.")]
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maximumCount);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
}

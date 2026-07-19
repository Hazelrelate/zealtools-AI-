using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using SelectionAssistant.App.Result;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace SelectionAssistant.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class ResultWindowTests
{
    [TestMethod]
    public void Streaming_AppendsVisibleDeltasUntilCompleted()
    {
        RunWithHost("stream", (process, automation, windowHandle) =>
        {
            var window = automation.FromHandle(windowHandle);
            var output = Find(window, "ResultOutput").AsTextBox();
            var state = Find(window, "SessionState");

            WaitUntil(
                () => output.Text.Contains("第一段", StringComparison.Ordinal) &&
                    !output.Text.Contains("第三段", StringComparison.Ordinal),
                "首个流式增量");
            var partial = output.Text;
            WaitUntil(
                () => string.Equals(output.Text, "第一段第二段第三段", StringComparison.Ordinal),
                "完整流式结果");

            Assert.IsLessThan(output.Text.Length, partial.Length);
            Assert.AreEqual("已完成", state.Name);
            CloseWindow(window, process);
        });
    }

    [TestMethod]
    public void Stop_KeepsPartialOutputAndCancelsRemainingDeltas()
    {
        RunWithHost("stop", (process, automation, windowHandle) =>
        {
            var window = automation.FromHandle(windowHandle);
            var output = Find(window, "ResultOutput").AsTextBox();
            var state = Find(window, "SessionState");
            var stop = Find(window, "StopButton").AsButton();

            WaitUntil(() => output.Text.Length > 0, "停止前的首段文本");
            WaitUntil(() => stop.IsEnabled, "可用的停止按钮");
            stop.Invoke();
            WaitUntil(() => string.Equals(state.Name, "已停止", StringComparison.Ordinal), "停止状态");
            var partial = output.Text;
            Thread.Sleep(120);

            Assert.IsNotEmpty(partial);
            Assert.AreEqual(partial, output.Text);
            Assert.DoesNotContain("片段300", partial, StringComparison.Ordinal);
            CloseWindow(window, process);
        });
    }

    [TestMethod]
    public void FreeQuestion_FocusesPersistentFollowUpWithoutProviderCall()
    {
        RunWithHost("free", (process, automation, windowHandle) =>
        {
            var window = automation.FromHandle(windowHandle);
            var followUp = Find(window, "FollowUpInput");
            var send = Find(window, "SendFollowUpButton");

            WaitUntil(
                () => window.Properties.ItemStatus.Value?.Contains(
                    "ProviderCalls=0",
                    StringComparison.Ordinal) == true,
                "零 Provider 调用探针");

            Assert.IsTrue(followUp.Properties.HasKeyboardFocus.Value);
            Assert.IsFalse(followUp.IsOffscreen);
            Assert.IsFalse(send.IsEnabled);
            Assert.AreEqual("等待提问", Find(window, "SessionState").Name);
            CloseWindow(window, process);
        });
    }

    [TestMethod]
    public void Actions_PinSwitchCopyWritebackAndFollowUpStaySessionLocal()
    {
        RunWithHost("actions", (process, automation, windowHandle) =>
        {
            var window = automation.FromHandle(windowHandle);
            var output = Find(window, "ResultOutput").AsTextBox();
            WaitUntil(() => string.Equals(output.Text, "完整答案", StringComparison.Ordinal), "初始完整答案");

            var pin = Find(window, "PinButton").AsButton();
            pin.Invoke();
            WaitUntil(
                () => string.Equals(pin.Properties.ItemStatus.Value, "True", StringComparison.OrdinalIgnoreCase),
                "置顶状态");
            WaitForProbe(window, "Pinned=True");
            WaitForProbe(window, "WindowTopmost=True");

            var modelSelector = Find(window, "ModelSelector").AsComboBox();
            modelSelector.Select("备用模型");
            WaitUntil(
                () => Find(window, "ModelTitle").Name.Contains("备用模型", StringComparison.Ordinal),
                "会话模型标题");

            Find(window, "CopyButton").AsButton().Invoke();
            WaitForProbe(window, "Clipboard=完整答案");
            Find(window, "ReplaceButton").AsButton().Invoke();
            WaitForProbe(window, "Replace=1");
            Find(window, "InsertButton").AsButton().Invoke();
            WaitForProbe(window, "Insert=1");

            var followUp = Find(window, "FollowUpInput").AsTextBox();
            Assert.IsFalse(followUp.IsOffscreen);
            followUp.Text = "为什么？";
            Find(window, "SendFollowUpButton").AsButton().Invoke();
            WaitUntil(() => string.Equals(output.Text, "追问回答", StringComparison.Ordinal), "追问回答");
            WaitForProbe(window, "ProviderCalls=2");

            Assert.IsTrue(ResultWindow.ShouldSendFollowUp(Key.Enter, ModifierKeys.None));
            Assert.IsFalse(ResultWindow.ShouldSendFollowUp(Key.Enter, ModifierKeys.Shift));
            Assert.IsFalse(ResultWindow.ShouldSendFollowUp(Key.Space, ModifierKeys.None));
            CloseWindow(window, process);
        });
    }

    private static void RunWithHost(
        string scenario,
        Action<Process, UIA3Automation, nint> assertion)
    {
        using var process = StartResultHost(scenario);
        try
        {
            using var automation = new UIA3Automation();
            var windowHandle = WaitForWindow(process.Id, "划词助手结果");
            assertion(process, automation, windowHandle);
        }
        finally
        {
            StopExactProcess(process);
        }

        Assert.IsTrue(process.HasExited, $"结果窗口专用宿主 PID {process.Id} 仍在运行。");
    }

    private static Process StartResultHost(string scenario)
    {
        var executable = TestApplication.ResolveExecutable();
        Assert.IsTrue(File.Exists(executable), $"未找到结果窗口测试宿主：{executable}");
        return Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = $"--ui-test-result {scenario}",
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("无法启动结果窗口测试宿主。");
    }

    private static void CloseWindow(AutomationElement window, Process process)
    {
        Find(window, "CloseButton").AsButton().Invoke();
        Assert.IsTrue(process.WaitForExit(5_000), "关闭结果窗口后专用宿主未退出。");
    }

    private static void StopExactProcess(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        process.Kill();
        Assert.IsTrue(process.WaitForExit(5_000), $"无法清理专用宿主 PID {process.Id}。");
    }

    private static AutomationElement Find(AutomationElement root, string automationId) =>
        WaitForElement(
            () => root.FindFirstDescendant(
                condition => condition.ByAutomationId(automationId)),
            automationId);

    private static void WaitForProbe(AutomationElement window, string expected) =>
        WaitUntil(
            () => window.Properties.ItemStatus.Value?.Contains(
                expected,
                StringComparison.Ordinal) == true,
            expected);

    private static AutomationElement WaitForElement(
        Func<AutomationElement?> find,
        string description)
    {
        AutomationElement? result = null;
        WaitUntil(() => (result = find()) is not null, description);
        return result!;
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

            Thread.Sleep(10);
        }

        throw new AssertFailedException($"等待{description}超时。");
    }

    private static nint WaitForWindow(int processId, string title)
    {
        nint result = 0;
        WaitUntil(() =>
        {
            result = FindWindow(processId, title);
            return result != 0;
        }, $"窗口“{title}”");
        return result;
    }

    private static nint FindWindow(int processId, string title)
    {
        nint result = 0;
        _ = EnumWindows((window, parameter) =>
        {
            _ = parameter;
            if (GetWindowThreadProcessId(window, out var candidateProcessId) == 0 ||
                candidateProcessId != processId ||
                !IsWindowVisible(window))
            {
                return true;
            }

            var text = new StringBuilder(128);
            _ = GetWindowText(window, text, text.Capacity);
            if (!string.Equals(text.ToString(), title, StringComparison.Ordinal))
            {
                return true;
            }

            result = window;
            return false;
        }, 0);
        return result;
    }

    private delegate bool EnumWindowsProcedure(nint window, nint parameter);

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

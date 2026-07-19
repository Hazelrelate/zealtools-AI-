using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SelectionAssistant.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class SettingsWindowTests
{
    [TestMethod]
    public void DedicatedHost_ShowsFourPagesWithoutReadingCredentialPlaintext()
    {
        using var process = StartHost();
        try
        {
            using var automation = new UIA3Automation();
            var handle = WaitForWindow(process.Id, "本地划词助手设置");
            var window = automation.FromHandle(handle);

            Assert.IsNotNull(Find(window, "GeneralTab"));
            Assert.IsNotNull(Find(window, "ProvidersTab"));
            Assert.IsNotNull(Find(window, "SkillsTab"));
            Assert.IsNotNull(Find(window, "HistoryTab"));

            Find(window, "ProvidersTab").AsTabItem().Select();
            var key = Find(window, "ProviderApiKey");
            Assert.IsTrue(key.Properties.IsPassword.Value);

            Find(window, "SkillsTab").AsTabItem().Select();
            Assert.IsNotNull(Find(window, "SkillList"));
            Assert.IsNotNull(Find(window, "SaveSkillButton"));

            Find(window, "HistoryTab").AsTabItem().Select();
            Assert.IsNotNull(Find(window, "HistorySearch"));
            Assert.IsNotNull(Find(window, "HistoryList"));

            window.AsWindow().Close();
            Assert.IsTrue(process.WaitForExit(5_000), "关闭设置窗口后测试宿主未退出。");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                _ = process.WaitForExit(5_000);
            }
        }
    }

    private static Process StartHost()
    {
        var executable = TestApplication.ResolveExecutable();
        Assert.IsTrue(File.Exists(executable));
        return Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "--ui-test-settings",
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("无法启动设置窗口测试宿主。");
    }

    private static AutomationElement Find(AutomationElement root, string automationId)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            var element = root.FindFirstDescendant(
                condition => condition.ByAutomationId(automationId));
            if (element is not null)
            {
                return element;
            }

            Thread.Sleep(25);
        }

        throw new AssertFailedException($"等待元素 {automationId} 超时。");
    }

    private static nint WaitForWindow(int processId, string title)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            nint result = 0;
            _ = EnumWindows((window, ignoredParameter) =>
            {
                _ = ignoredParameter;
                _ = GetWindowThreadProcessId(window, out var candidateProcessId);
                if (candidateProcessId == processId && IsWindowVisible(window))
                {
                    var text = new StringBuilder(128);
                    _ = GetWindowText(window, text, text.Capacity);
                    if (string.Equals(text.ToString(), title, StringComparison.Ordinal))
                    {
                        result = window;
                        return false;
                    }
                }

                return true;
            }, 0);
            if (result != 0)
            {
                return result;
            }

            Thread.Sleep(25);
        }

        throw new AssertFailedException("等待设置窗口超时。");
    }

    private delegate bool EnumWindowsProcedure(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProcedure callback, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out int processId);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1838:Avoid StringBuilder parameters for P/Invokes", Justification = "This UI test reads one short window title synchronously.")]
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maximumCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
}

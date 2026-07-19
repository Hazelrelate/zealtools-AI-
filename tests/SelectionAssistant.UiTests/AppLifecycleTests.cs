using FlaUI.UIA3;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SelectionAssistant.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class AppLifecycleTests
{
    [TestMethod]
    public void PrimaryTray_SecondaryActivation_AndExitCommandLeaveNoProcess()
    {
        var token = $"lifecycle-{Guid.NewGuid():N}";
        var executable = TestApplication.ResolveExecutable();
        var dataDirectory = LifecycleDataDirectory(token);
        EnsureSafeTestDirectory(dataDirectory);
        if (Directory.Exists(dataDirectory))
        {
            Directory.Delete(dataDirectory, recursive: true);
        }

        using var primary = Start(executable, $"--ui-test-lifecycle {token}");
        try
        {
            using var automation = new UIA3Automation();
            var probeHandle = WaitForWindow(
                primary.Id,
                $"SelectionAssistant.Lifecycle.{token}.TrayVisible=True");
            var probe = automation.FromHandle(probeHandle);
            Assert.AreEqual("TrayVisible=True", probe.Properties.ItemStatus.Value);

            using var secondary = Start(executable, $"--ui-test-lifecycle {token}");
            Assert.IsTrue(secondary.WaitForExit(5_000), "第二实例未立即退出。");
            Assert.AreEqual(0, secondary.ExitCode);
            _ = WaitForWindow(primary.Id, "本地划词助手设置");

            using var exit = Start(
                executable,
                $"--ui-test-lifecycle {token} --exit-running-instance");
            Assert.IsTrue(exit.WaitForExit(12_000), "退出命令实例未完成。");
            Assert.AreEqual(0, exit.ExitCode);
            Assert.IsTrue(primary.WaitForExit(5_000), "主实例未在退出命令后结束。");
        }
        finally
        {
            if (!primary.HasExited)
            {
                primary.Kill();
                _ = primary.WaitForExit(5_000);
            }

            EnsureSafeTestDirectory(dataDirectory);
            if (Directory.Exists(dataDirectory))
            {
                Directory.Delete(dataDirectory, recursive: true);
            }
        }
    }

    private static Process Start(string executable, string arguments) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("无法启动应用生命周期测试进程。");

    private static string LifecycleDataDirectory(string token) => Path.GetFullPath(Path.Combine(
        Path.GetTempPath(),
        "SelectionAssistant.Tests",
        token));

    private static void EnsureSafeTestDirectory(string path)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "SelectionAssistant.Tests"));
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("生命周期测试目录越出专用临时根目录。");
        }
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
                    var text = new StringBuilder(256);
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

            Process process;
            try
            {
                process = Process.GetProcessById(processId);
            }
            catch (ArgumentException)
            {
                Assert.Fail($"应用进程 {processId} 在窗口出现前已退出。");
                return 0;
            }

            using (process)
            {
                if (process.HasExited)
                {
                    break;
                }
            }

            Thread.Sleep(25);
        }

        throw new AssertFailedException($"等待窗口“{title}”超时。");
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
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1838:Avoid StringBuilder parameters for P/Invokes", Justification = "This UI test reads short window titles synchronously.")]
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maximumCount);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The UI test project does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
}

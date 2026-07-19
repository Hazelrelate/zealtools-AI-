using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SelectionAssistant.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class InstalledAppTests
{
    private const string ExecutableEnvironmentVariable = "SELECTION_ASSISTANT_EXE";
    private const string ExitArgument = "--exit-running-instance";
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    public void InstalledApplication_IsVersionedSingleInstanceWithTrayAndGracefulExit()
    {
        var executable = Environment.GetEnvironmentVariable(ExecutableEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(executable))
        {
            Assert.Inconclusive(
                $"Set {ExecutableEnvironmentVariable} to the published or installed executable.");
            return;
        }

        executable = Path.GetFullPath(executable);
        Assert.IsTrue(File.Exists(executable), $"Installed executable not found: {executable}");
        var version = FileVersionInfo.GetVersionInfo(executable).FileVersion;
        Assert.IsFalse(string.IsNullOrWhiteSpace(version), "The installed executable has no file version.");

        RequestExit(executable);
        Assert.IsTrue(
            WaitUntil(() => CountMatchingProcesses(executable) == 0, ProcessTimeout),
            "A previous installed application instance did not exit.");

        var token = $"installed-{Guid.NewGuid():N}";
        var lifecycleArguments = $"--ui-test-lifecycle {token}";
        using var primary = Start(executable, lifecycleArguments);
        try
        {
            Assert.IsTrue(
                WaitUntil(() => !primary.HasExited, TimeSpan.FromSeconds(1)),
                "The installed application exited during startup.");
            AssertTrayIconAppears(primary.Id, token);

            using var secondary = Start(executable, lifecycleArguments);
            Assert.IsTrue(
                secondary.WaitForExit((int)ProcessTimeout.TotalMilliseconds),
                "The secondary instance did not exit.");
            Assert.IsFalse(primary.HasExited, "The primary instance exited unexpectedly.");
            Assert.AreEqual(1, CountMatchingProcesses(executable));

            RequestExit(executable, lifecycleArguments);
            Assert.IsTrue(
                primary.WaitForExit((int)ProcessTimeout.TotalMilliseconds),
                "The primary instance did not exit after --exit-running-instance.");
            Assert.AreEqual(0, CountMatchingProcesses(executable));
        }
        finally
        {
            if (!primary.HasExited)
            {
                RequestExit(executable, lifecycleArguments);
                if (!primary.WaitForExit((int)ProcessTimeout.TotalMilliseconds))
                {
                    primary.Kill(entireProcessTree: true);
                    _ = primary.WaitForExit((int)ProcessTimeout.TotalMilliseconds);
                }
            }
        }
    }

    private static Process Start(string executable, string? arguments = null) =>
        Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? string.Empty,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("Unable to start the installed application.");

    private static void RequestExit(string executable, string? prefixArguments = null)
    {
        var arguments = string.IsNullOrWhiteSpace(prefixArguments)
            ? ExitArgument
            : $"{prefixArguments} {ExitArgument}";
        using var command = Start(executable, arguments);
        Assert.IsTrue(
            command.WaitForExit((int)ProcessTimeout.TotalMilliseconds),
            "The --exit-running-instance command did not return.");
    }

    private static int CountMatchingProcesses(string executable)
    {
        var processName = Path.GetFileNameWithoutExtension(executable);
        var count = 0;
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(
                            process.MainModule?.FileName,
                            executable,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The process exited while it was being inspected.
                }
                catch (Win32Exception)
                {
                    // An inaccessible process cannot be this current-user test installation.
                }
            }
        }

        return count;
    }

    private static void AssertTrayIconAppears(int processId, string token)
    {
        var title = $"SelectionAssistant.Lifecycle.{token}.TrayVisible=True";
        var appeared = WaitUntil(
            () => ProcessOwnsWindowWithTitle(processId, title),
            ProcessTimeout);

        Assert.IsTrue(appeared, "The published application did not report a visible tray icon.");
    }

    private static bool ProcessOwnsWindowWithTitle(int processId, string expectedTitle)
    {
        var found = false;
        _ = EnumWindows((window, ignoredParameter) =>
        {
            _ = GetWindowThreadProcessId(window, out var candidateProcessId);
            if (candidateProcessId != (uint)processId)
            {
                return true;
            }

            var title = new char[256];
            var titleLength = GetWindowText(window, title, title.Length);
            found = string.Equals(
                new string(title, 0, titleLength),
                expectedTitle,
                StringComparison.Ordinal);
            return !found;
        }, 0);
        return found;
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return condition();
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, [Out] char[] text, int maximumCount);
}

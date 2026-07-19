using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Selection;
using SelectionAssistant.Infrastructure.Windows;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SelectionAssistant.Infrastructure.Tests.Selection;

[TestClass]
[TestCategory("Integration")]
[DoNotParallelize]
public sealed class SelectionSourceHarnessIntegrationTests
{
    private const string ExpectedSelection = "stable selected text";
    private static readonly string[] ExpectedFormats =
    [
        DataFormats.UnicodeText,
        DataFormats.Text,
        DataFormats.Html,
        DataFormats.Rtf,
        DataFormats.Bitmap,
        DataFormats.FileDrop
    ];

    [TestMethod]
    public async Task RealClipboardAndSendInput_CaptureExactSelectionAndRestoreSixFormats()
    {
        RequireInteractiveDesktop();
        using var clipboard = new ClipboardService();
        var userClipboard = CaptureUserClipboardOrInconclusive(clipboard);
        Process? harness = null;
        try
        {
            clipboard.SetDataObject(CreateFixedMultiformatData(), copy: true);
            var before = ReadFixedClipboardFingerprint(clipboard);
            harness = StartHarness(noSelection: false);

            var result = await CaptureFromHarnessAsync(harness, clipboard);

            Assert.AreEqual(
                SelectionCaptureStatus.Success,
                result.Status,
                $"Selection capture failed with {result.Failure}.");
            Assert.AreEqual(ExpectedSelection, result.Selection!.Text);
            Assert.IsTrue(ExpectedFormats.All(before.Formats.Contains));
            AssertFingerprint(before, ReadFixedClipboardFingerprint(clipboard));
        }
        finally
        {
            StopOwnedHarness(harness);
            userClipboard.Restore();
        }
    }

    [TestMethod]
    public async Task RealClipboardAndSendInput_NoSelectionReturnsEmptyAndRestoresClipboard()
    {
        RequireInteractiveDesktop();
        using var clipboard = new ClipboardService();
        var userClipboard = CaptureUserClipboardOrInconclusive(clipboard);
        Process? harness = null;
        try
        {
            clipboard.SetDataObject(CreateFixedMultiformatData(), copy: true);
            var before = ReadFixedClipboardFingerprint(clipboard);
            harness = StartHarness(noSelection: true);

            var result = await CaptureFromHarnessAsync(harness, clipboard);

            Assert.AreEqual(
                SelectionCaptureStatus.Empty,
                result.Status,
                $"No-selection capture failed with {result.Failure}.");
            Assert.IsNull(result.Selection);
            AssertFingerprint(before, ReadFixedClipboardFingerprint(clipboard));
        }
        finally
        {
            StopOwnedHarness(harness);
            userClipboard.Restore();
        }
    }

    private static async Task<SelectionCaptureResult> CaptureFromHarnessAsync(Process harness, ClipboardService clipboard)
    {
        harness.WaitForInputIdle(10_000);
        var window = WaitForMainWindow(harness);
        var native = new WindowNativeApi();
        var threadId = native.GetWindowThreadProcessId(window, out var processId);
        Assert.AreNotEqual(0u, threadId);
        var trigger = new TriggerContext(
            new NativeWindowHandle(window),
            "SelectionSource",
            processId,
            threadId,
            new ScreenPoint(20, 20),
            TriggerCause.HotKey);
        var service = new SelectionCaptureService(
            clipboard,
            new SendInputKeyboard(),
            new ForegroundWindowService(TimeProvider.System),
            TimeProvider.System);
        return await service.CaptureAsync(trigger, CancellationToken.None);
    }

    private static nint WaitForMainWindow(Process process)
    {
        var timeout = Stopwatch.StartNew();
        while (timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            process.Refresh();
            if (process.MainWindowHandle != 0)
            {
                return process.MainWindowHandle;
            }
            Thread.Sleep(25);
        }
        Assert.Fail("Harness window did not become ready.");
        return 0;
    }

    private static Process StartHarness(bool noSelection)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "SelectionSourceHarness", "SelectionSource.exe");
        Assert.IsTrue(File.Exists(executable), "SelectionSource harness was not copied to the test output.");
        return Process.Start(new ProcessStartInfo
        {
            FileName = executable,
            Arguments = noSelection ? "--no-selection" : string.Empty,
            UseShellExecute = false
        })!;
    }

    private static void StopOwnedHarness(Process? process)
    {
        if (process is null)
        {
            return;
        }

        using (process)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5_000);
            }
        }
    }

    private static DataObject CreateFixedMultiformatData()
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "fixed clipboard text", autoConvert: false);
        data.SetData(DataFormats.Text, "fixed clipboard text", autoConvert: false);
        data.SetData(DataFormats.Html, new byte[] { 1, 2, 3, 4 }, autoConvert: false);
        data.SetData(DataFormats.Rtf, new MemoryStream(new byte[] { 5, 6, 7, 8 }), autoConvert: false);
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 9, 10, 11, 255 }, 4);
        bitmap.Freeze();
        data.SetData(DataFormats.Bitmap, bitmap, autoConvert: false);
        var existingFixture = Path.Combine(
            AppContext.BaseDirectory,
            "SelectionSourceHarness",
            "SelectionSource.exe");
        data.SetFileDropList(new StringCollection { existingFixture });
        return data;
    }

    private static ClipboardFingerprint ReadFixedClipboardFingerprint(ClipboardService clipboard)
    {
        var data = ((ClipboardSnapshot)clipboard.CaptureSnapshot()).CreateDataObject();
        var bitmap = (BitmapSource)data.GetData(DataFormats.Bitmap, false)!;
        var stride = checked((bitmap.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        var fileDrop = data.GetData(DataFormats.FileDrop, false) switch
        {
            StringCollection files => files.Cast<string>().ToArray(),
            string[] files => files,
            _ => []
        };
        return new ClipboardFingerprint(
            data.GetFormats(false).Order(StringComparer.Ordinal).ToArray(),
            (string)data.GetData(DataFormats.UnicodeText, false)!,
            PayloadHex(data.GetData(DataFormats.Html, false)!),
            PayloadHex(data.GetData(DataFormats.Rtf, false)!),
            Convert.ToHexString(pixels),
            fileDrop);
    }

    private static string PayloadHex(object payload) => payload switch
    {
        byte[] bytes => Convert.ToHexString(bytes),
        MemoryStream stream => Convert.ToHexString(stream.ToArray()),
        Stream stream => Convert.ToHexString(ReadStream(stream)),
        string text => Convert.ToHexString(Encoding.UTF8.GetBytes(text)),
        _ => payload.GetType().Name
    };

    private static byte[] ReadStream(Stream stream)
    {
        var position = stream.CanSeek ? stream.Position : (long?)null;
        try
        {
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
        finally
        {
            if (position.HasValue)
            {
                stream.Position = position.Value;
            }
        }
    }

    private static void AssertFingerprint(ClipboardFingerprint expected, ClipboardFingerprint actual)
    {
        CollectionAssert.AreEqual(expected.Formats, actual.Formats);
        Assert.AreEqual(expected.UnicodeText, actual.UnicodeText);
        Assert.AreEqual(expected.HtmlBytes, actual.HtmlBytes);
        Assert.AreEqual(expected.RtfBytes, actual.RtfBytes);
        Assert.AreEqual(expected.BitmapBytes, actual.BitmapBytes);
        CollectionAssert.AreEqual(expected.FileDrop, actual.FileDrop);
    }

    private static void RequireInteractiveDesktop()
    {
        if (!Environment.UserInteractive || Process.GetCurrentProcess().SessionId == 0)
        {
            Assert.Inconclusive("An interactive Windows desktop is required for the real clipboard and SendInput test.");
        }
    }

    private static IClipboardSnapshot CaptureUserClipboardOrInconclusive(ClipboardService clipboard)
    {
        try
        {
            return clipboard.CaptureSnapshot();
        }
        catch (COMException exception) when (exception.ErrorCode == unchecked((int)0x800401D0))
        {
            Assert.Inconclusive("The current Windows session reports an interactive user but does not expose an accessible clipboard (CLIPBRD_E_CANT_OPEN). No clipboard data was changed.");
            throw;
        }
        catch (InvalidOperationException exception) when (
            exception is ClipboardAccessException or ClipboardSnapshotException)
        {
            Assert.Inconclusive(
                "The existing clipboard could not be preserved completely. No clipboard data was changed.");
            throw;
        }
    }

    private sealed record ClipboardFingerprint(
        string[] Formats,
        string UnicodeText,
        string HtmlBytes,
        string RtfBytes,
        string BitmapBytes,
        string[] FileDrop);
}

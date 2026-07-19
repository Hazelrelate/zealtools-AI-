using SelectionAssistant.Infrastructure.Selection;
using System.Collections.Specialized;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SelectionAssistant.Infrastructure.Tests.Selection;

[TestClass]
public sealed class ClipboardSnapshotTests
{
    private static readonly string[] ExpectedFileDrop = [@"C:\one.txt"];

    [TestMethod]
    public void Snapshot_UsesNonAutoConvertedFormatsAndDeepCopiesKnownPayloads()
    {
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 1, 2, 3, 4 }, 4);
        var files = new StringCollection { @"C:\one.txt" };
        var htmlBytes = new byte[] { 1, 2, 3 };
        var rtfStream = new MemoryStream(new byte[] { 4, 5, 6 });
        rtfStream.Position = 2;
        var source = new RecordingDataObject(new Dictionary<string, object>
        {
            [DataFormats.UnicodeText] = "original",
            [DataFormats.Text] = "ansi text",
            [DataFormats.Html] = htmlBytes,
            [DataFormats.Rtf] = rtfStream,
            [DataFormats.Bitmap] = bitmap,
            [DataFormats.FileDrop] = files
        });

        var snapshot = ClipboardSnapshot.Capture(source, (_, _) => { });
        htmlBytes[0] = 9;
        files[0] = @"C:\changed.txt";

        var restored = snapshot.CreateDataObject();

        Assert.IsTrue(source.FormatsRequestedWithoutAutoConvert);
        Assert.AreEqual("original", restored.GetData(DataFormats.UnicodeText, false));
        Assert.AreEqual("ansi text", restored.GetData(DataFormats.Text, false));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, (byte[])restored.GetData(DataFormats.Html, false)!);
        CollectionAssert.AreEqual(new byte[] { 4, 5, 6 }, ((MemoryStream)restored.GetData(DataFormats.Rtf, false)!).ToArray());
        Assert.AreEqual(2, rtfStream.Position);
        CollectionAssert.AreEqual(
            ExpectedFileDrop,
            ReadFileDrop(restored));
        var restoredBitmap = (BitmapSource)restored.GetData(DataFormats.Bitmap, false)!;
        Assert.IsTrue(restoredBitmap.IsFrozen);
        Assert.AreNotSame(bitmap, restoredBitmap);
    }

    [TestMethod]
    public void Snapshot_UnknownSafeBytesAreBestEffortDeepCopied()
    {
        var bytes = new byte[] { 7, 8 };
        var snapshot = ClipboardSnapshot.Capture(
            new RecordingDataObject(new Dictionary<string, object> { ["SafeCustom"] = bytes }),
            (_, _) => Assert.Fail("Safe payload should not be diagnosed."));
        bytes[0] = 0;

        CollectionAssert.AreEqual(new byte[] { 7, 8 }, (byte[])snapshot.CreateDataObject().GetData("SafeCustom", false)!);
    }

    [TestMethod]
    public void Snapshot_KnownFormatCopyFailureAbortsInsteadOfSilentlyLosingFormat()
    {
        var source = new RecordingDataObject(new Dictionary<string, object>
        {
            [DataFormats.Bitmap] = new UnsafePayload("fixed-test-value")
        });

        var error = Assert.ThrowsExactly<ClipboardSnapshotException>(
            () => ClipboardSnapshot.Capture(source, (_, _) => Assert.Fail("Known failures must not be downgraded.")));

        Assert.AreEqual(DataFormats.Bitmap, error.Format);
    }

    [TestMethod]
    public void Snapshot_FileDropAndUnknownSafeStringArraysAreCloned()
    {
        var files = new[] { @"C:\one.txt" };
        var custom = new[] { "one", "two" };
        var snapshot = ClipboardSnapshot.Capture(
            new RecordingDataObject(new Dictionary<string, object>
            {
                [DataFormats.FileDrop] = files,
                ["CustomStrings"] = custom
            }),
            (_, _) => Assert.Fail("Safe arrays should be copied."));
        files[0] = @"C:\changed.txt";
        custom[0] = "changed";

        var restored = snapshot.CreateDataObject();
        CollectionAssert.AreEqual(
            ExpectedFileDrop,
            ReadFileDrop(restored));
        Assert.AreEqual("one", ((string[])restored.GetData("CustomStrings", false)!)[0]);
    }

    [TestMethod]
    public async Task ClipboardService_AllOperationsUseOneStaDispatcherAndRestoreFailsAfterShutdown()
    {
        var api = new ThreadRecordingClipboardApi();
        var service = new ClipboardService(api, null);
        var snapshot = service.CaptureSnapshot();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() => service.SetText(index.ToString(CultureInfo.InvariantCulture)))));
        snapshot.Restore();

        Assert.IsTrue(api.ApartmentStates.All(state => state == ApartmentState.STA));
        Assert.IsTrue(api.ThreadIds.All(id => id == service.DispatcherThreadId));
        service.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(snapshot.Restore);
    }

    [TestMethod]
    public void ClipboardService_TransientCannotOpenRetriesAndSucceedsOnThirdAttempt()
    {
        var api = new RetryingClipboardApi(failuresBeforeSuccess: 2);
        var retryDelay = new RecordingClipboardRetryDelay();
        using var service = new ClipboardService(api, null, retryDelay);

        Assert.AreEqual("available", service.GetUnicodeText());
        Assert.AreEqual(3, api.GetTextCalls);
        CollectionAssert.AreEqual(
            new[] { TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100) },
            retryDelay.Delays);
        Assert.AreEqual(TimeSpan.FromMilliseconds(150), retryDelay.Delays.Aggregate(TimeSpan.Zero, (total, delay) => total + delay));
    }

    [TestMethod]
    public void ClipboardService_CannotOpenAfterSeventhAttemptPropagatesWithoutEighthCall()
    {
        var api = new RetryingClipboardApi(failuresBeforeSuccess: 7);
        var retryDelay = new RecordingClipboardRetryDelay();
        using var service = new ClipboardService(api, null, retryDelay);

        var error = Assert.ThrowsExactly<COMException>(() => service.GetUnicodeText());

        Assert.AreEqual(unchecked((int)0x800401D0), error.ErrorCode);
        Assert.AreEqual(7, api.GetTextCalls);
        Assert.AreEqual(TimeSpan.FromMilliseconds(2750), retryDelay.Delays.Aggregate(TimeSpan.Zero, (total, delay) => total + delay));
    }

    [TestMethod]
    public void ClipboardService_DelayedKnownPayload_ReopensDataObjectAndSucceeds()
    {
        var api = new DelayedFileDropClipboardApi(failuresBeforeSuccess: 2);
        var retryDelay = new RecordingClipboardRetryDelay();
        using var service = new ClipboardService(api, null, retryDelay);

        var snapshot = (ClipboardSnapshot)service.CaptureSnapshot();

        Assert.AreEqual(3, api.GetDataObjectCalls);
        CollectionAssert.AreEqual(
            new[] { TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100) },
            retryDelay.Delays);
        CollectionAssert.AreEqual(ExpectedFileDrop, ReadFileDrop(snapshot.CreateDataObject()));
    }

    [TestMethod]
    public void Snapshot_UnknownUnsafeTypeIsSkippedAndDiagnosticNeverContainsPayload()
    {
        const string secret = "USER_CLIPBOARD_SECRET";
        var diagnostics = new List<(string Format, string ExceptionType)>();
        var source = new RecordingDataObject(new Dictionary<string, object> { ["Unsafe"] = new UnsafePayload(secret) });

        var snapshot = ClipboardSnapshot.Capture(source, (format, exceptionType) => diagnostics.Add((format, exceptionType)));

        CollectionAssert.DoesNotContain(snapshot.CreateDataObject().GetFormats(false), "Unsafe");
        Assert.IsFalse(snapshot.IsComplete);
        Assert.HasCount(1, diagnostics);
        Assert.AreEqual("Unsafe", diagnostics[0].Format);
        Assert.IsFalse(diagnostics[0].ExceptionType.Contains(secret, StringComparison.Ordinal));
    }

    [TestMethod]
    public void ClipboardService_IncompleteUnknownFormatSnapshotThrowsBeforeItCanBeUsed()
    {
        var api = new IncompleteClipboardApi();
        using var service = new ClipboardService(api, (_, _) => { });

        Assert.ThrowsExactly<ClipboardAccessException>(() => service.CaptureSnapshot());

        Assert.AreEqual(0, api.SetCalls);
    }

    private static string[] ReadFileDrop(DataObject data) =>
        data.GetData(DataFormats.FileDrop, false) switch
        {
            StringCollection collection => collection.Cast<string>().ToArray(),
            string[] array => array,
            _ => [],
        };

    private sealed record UnsafePayload(string Value);
}

internal sealed class ThreadRecordingClipboardApi : IClipboardApi
{
    public List<int> ThreadIds { get; } = [];
    public List<ApartmentState> ApartmentStates { get; } = [];
    public IDataObject? GetDataObject()
    {
        Record();
        return new DataObject(DataFormats.UnicodeText, "original");
    }
    public void SetDataObject(object data, bool copy) => Record();
    public string? GetUnicodeText()
    {
        Record();
        return "text";
    }
    public void SetText(string text) => Record();
    private void Record()
    {
        ThreadIds.Add(Environment.CurrentManagedThreadId);
        ApartmentStates.Add(Thread.CurrentThread.GetApartmentState());
    }
}

internal sealed class RetryingClipboardApi(int failuresBeforeSuccess) : IClipboardApi
{
    public int GetTextCalls { get; private set; }
    public IDataObject? GetDataObject() => new DataObject();
    public void SetDataObject(object data, bool copy) { }
    public string? GetUnicodeText()
    {
        GetTextCalls++;
        if (GetTextCalls <= failuresBeforeSuccess)
        {
            throw Marshal.GetExceptionForHR(unchecked((int)0x800401D0))!;
        }
        return "available";
    }
    public void SetText(string text) { }
}

internal sealed class DelayedFileDropClipboardApi(int failuresBeforeSuccess) : IClipboardApi
{
    public int GetDataObjectCalls { get; private set; }

    public IDataObject? GetDataObject()
    {
        GetDataObjectCalls++;
        return new DelayedFileDropDataObject(GetDataObjectCalls > failuresBeforeSuccess);
    }

    public void SetDataObject(object data, bool copy) { }
    public string? GetUnicodeText() => null;
    public void SetText(string text) { }
}

internal sealed class DelayedFileDropDataObject(bool payloadAvailable) : IDataObject
{
    public object? GetData(string format, bool autoConvert) =>
        format == DataFormats.FileDrop && payloadAvailable
            ? new StringCollection { @"C:\one.txt" }
            : null;

    public object? GetData(string format) => GetData(format, true);
    public object? GetData(Type format) => null;
    public bool GetDataPresent(string format, bool autoConvert) => format == DataFormats.FileDrop;
    public bool GetDataPresent(string format) => GetDataPresent(format, true);
    public bool GetDataPresent(Type format) => false;
    public string[] GetFormats(bool autoConvert) => [DataFormats.FileDrop];
    public string[] GetFormats() => GetFormats(true);
    public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
    public void SetData(string format, object data) => throw new NotSupportedException();
    public void SetData(Type format, object data) => throw new NotSupportedException();
    public void SetData(object data) => throw new NotSupportedException();
}

internal sealed class RecordingClipboardRetryDelay : IClipboardRetryDelay
{
    public List<TimeSpan> Delays { get; } = [];
    public void Sleep(TimeSpan delay) => Delays.Add(delay);
}

internal sealed class IncompleteClipboardApi : IClipboardApi
{
    public int SetCalls { get; private set; }
    public IDataObject? GetDataObject() => new RecordingDataObject(
        new Dictionary<string, object> { ["UnknownUnsafe"] = new object() });
    public void SetDataObject(object data, bool copy) => SetCalls++;
    public string? GetUnicodeText() => null;
    public void SetText(string text) => SetCalls++;
}

internal sealed class RecordingDataObject(IReadOnlyDictionary<string, object> values) : IDataObject
{
    public bool FormatsRequestedWithoutAutoConvert { get; private set; }
    public object? GetData(string format, bool autoConvert) => values.TryGetValue(format, out var value) ? value : null;
    public object? GetData(string format) => GetData(format, true);
    public object? GetData(Type format) => null;
    public bool GetDataPresent(string format, bool autoConvert) => values.ContainsKey(format);
    public bool GetDataPresent(string format) => values.ContainsKey(format);
    public bool GetDataPresent(Type format) => false;
    public string[] GetFormats(bool autoConvert)
    {
        FormatsRequestedWithoutAutoConvert = !autoConvert;
        return [.. values.Keys];
    }
    public string[] GetFormats() => GetFormats(true);
    public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
    public void SetData(string format, object data) => throw new NotSupportedException();
    public void SetData(Type format, object data) => throw new NotSupportedException();
    public void SetData(object data) => throw new NotSupportedException();
}

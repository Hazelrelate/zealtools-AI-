using SelectionAssistant.Core.Windows;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SelectionAssistant.Infrastructure.Selection;

public sealed class ClipboardSnapshot : IClipboardSnapshot
{
    private static readonly HashSet<string> KnownFormats = new(StringComparer.Ordinal)
    {
        DataFormats.UnicodeText,
        DataFormats.Text,
        DataFormats.Html,
        DataFormats.Rtf,
        DataFormats.Bitmap,
        DataFormats.FileDrop
    };

    private readonly IReadOnlyList<ClipboardEntry> _entries;
    private readonly Action<ClipboardSnapshot>? _restore;

    private ClipboardSnapshot(IReadOnlyList<ClipboardEntry> entries, bool isComplete, Action<ClipboardSnapshot>? restore)
    {
        _entries = entries;
        IsComplete = isComplete;
        _restore = restore;
    }

    internal bool IsComplete { get; }

    internal static ClipboardSnapshot Capture(
        IDataObject? source,
        Action<string, string> diagnostic,
        Action<ClipboardSnapshot>? restore = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        if (source is null)
        {
            return new ClipboardSnapshot([], isComplete: true, restore);
        }

        var entries = new List<ClipboardEntry>();
        var isComplete = true;
        foreach (var format in source.GetFormats(autoConvert: false))
        {
            var knownFormat = KnownFormats.Contains(format);
            try
            {
                var value = source.GetData(format, autoConvert: false);
                if (value is null)
                {
                    throw new InvalidDataException("Clipboard format returned no payload.");
                }

                var clone = CloneSafeValue(format, value, knownFormat);
                entries.Add(new ClipboardEntry(format, clone));
            }
            catch (Exception exception)
            {
                if (knownFormat)
                {
                    throw new ClipboardSnapshotException(format, exception);
                }
                isComplete = false;
                diagnostic(format, exception.GetType().Name);
            }
        }

        return new ClipboardSnapshot(entries, isComplete, restore);
    }

    internal DataObject CreateDataObject()
    {
        var data = new DataObject();
        foreach (var entry in _entries)
        {
            if (entry.Format == DataFormats.FileDrop)
            {
                var files = entry.Value switch
                {
                    StringCollection collection => CloneFileDrop(collection),
                    string[] array => ToFileDropCollection(array),
                    _ => throw new NotSupportedException(
                        "Known file-drop clipboard format had an unsupported payload type.")
                };
                data.SetFileDropList(files);
                continue;
            }

            data.SetData(entry.Format, entry.Value, autoConvert: false);
        }

        return data;
    }

    public void Restore()
    {
        if (_restore is null)
        {
            throw new InvalidOperationException("This snapshot is not associated with a clipboard dispatcher.");
        }

        _restore(this);
    }

    private static object CloneSafeValue(string format, object value, bool knownFormat)
    {
        if (!knownFormat)
        {
            return CloneWhitelistedValue(value);
        }

        if (format == DataFormats.Bitmap && value is BitmapSource bitmap)
        {
            return CloneBitmap(bitmap);
        }
        if (format == DataFormats.FileDrop && value is StringCollection files)
        {
            return CloneFileDrop(files);
        }
        if (format == DataFormats.FileDrop && value is string[] fileArray)
        {
            return fileArray.ToArray();
        }
        if (format != DataFormats.Bitmap &&
            format != DataFormats.FileDrop &&
            value is string or byte[] or Stream)
        {
            return CloneWhitelistedValue(value);
        }
        throw new NotSupportedException("Known clipboard format had an unsupported payload type.");
    }

    private static object CloneWhitelistedValue(object value) => value switch
    {
        string text => new string(text.AsSpan()),
        byte[] bytes => bytes.ToArray(),
        Stream stream => CloneStream(stream),
        BitmapSource bitmap => CloneBitmap(bitmap),
        StringCollection strings => CloneFileDrop(strings),
        string[] strings => strings.ToArray(),
        _ => throw new NotSupportedException("Unknown clipboard format payload type is not on the safe copy list.")
    };

    private static MemoryStream CloneStream(Stream stream)
    {
        var originalPosition = stream.CanSeek ? stream.Position : (long?)null;
        try
        {
            if (stream.CanSeek)
            {
                stream.Position = 0;
            }

            var copy = new MemoryStream();
            stream.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
        finally
        {
            if (originalPosition.HasValue)
            {
                stream.Position = originalPosition.Value;
            }
        }
    }

    private static BitmapSource CloneBitmap(BitmapSource bitmap)
    {
        var format = bitmap.Format;
        var stride = checked((bitmap.PixelWidth * format.BitsPerPixel + 7) / 8);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);
        var clone = BitmapSource.Create(
            bitmap.PixelWidth,
            bitmap.PixelHeight,
            bitmap.DpiX,
            bitmap.DpiY,
            format,
            bitmap.Palette,
            pixels,
            stride);
        clone.Freeze();
        return clone;
    }

    private static StringCollection CloneFileDrop(StringCollection files)
    {
        var copy = new StringCollection();
        copy.AddRange(files.Cast<string>().ToArray());
        return copy;
    }

    private static StringCollection ToFileDropCollection(IEnumerable<string> files)
    {
        var copy = new StringCollection();
        copy.AddRange(files.ToArray());
        return copy;
    }

    private sealed record ClipboardEntry(string Format, object Value);
}

internal sealed class ClipboardSnapshotException : InvalidOperationException
{
    internal ClipboardSnapshotException(string format, Exception innerException)
        : base($"Clipboard format '{format}' could not be snapshotted.", innerException)
    {
        Format = format;
    }

    internal string Format { get; }
}

internal sealed class ClipboardAccessException : InvalidOperationException
{
    internal ClipboardAccessException()
        : base("The clipboard contains a format that cannot be safely preserved.")
    {
    }
}

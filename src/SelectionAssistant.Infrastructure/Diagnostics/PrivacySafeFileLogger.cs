using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SelectionAssistant.Infrastructure.Diagnostics;

public sealed record DiagnosticEvent(
    DateTimeOffset Timestamp,
    string Module,
    string ProviderDisplayName,
    string ErrorType,
    int? StatusCode);

public sealed partial class PrivacySafeFileLogger : IDisposable
{
    private const long DefaultMaxBytes = 5L * 1024 * 1024;
    private const int DefaultRetentionDays = 7;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly long _maxBytes;
    private readonly int _retentionDays;
    private readonly TimeProvider _timeProvider;
    private DateOnly _lastPrunedDay;
    private bool _disposed;

    public PrivacySafeFileLogger(
        string directory,
        long maxBytes = DefaultMaxBytes,
        int retentionDays = DefaultRetentionDays,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(retentionDays);

        _directory = Path.GetFullPath(directory);
        _maxBytes = maxBytes;
        _retentionDays = retentionDays;
        _timeProvider = timeProvider ?? TimeProvider.System;
        Directory.CreateDirectory(_directory);
        _lastPrunedDay = GetCurrentDay();
        PruneExpiredFiles(_lastPrunedDay);
    }

    public async Task WriteAsync(
        DiagnosticEvent diagnosticEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diagnosticEvent);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var payload = Serialize(diagnosticEvent);
        if (payload.LongLength > _maxBytes)
        {
            throw new InvalidOperationException("The diagnostic event exceeds the log file size limit.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Directory.CreateDirectory(_directory);
            var currentDay = GetCurrentDay();
            if (currentDay != _lastPrunedDay)
            {
                PruneExpiredFiles(currentDay);
                _lastPrunedDay = currentDay;
            }

            var path = SelectLogPath(diagnosticEvent.Timestamp, payload.LongLength);
            await using var stream = new FileStream(
                path,
                FileMode.Append,
                FileAccess.Write,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await stream.WriteAsync(payload, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    private static byte[] Serialize(DiagnosticEvent diagnosticEvent)
    {
        var json = JsonSerializer.Serialize(diagnosticEvent, JsonOptions);
        return Utf8.GetBytes(json + "\n");
    }

    private string SelectLogPath(DateTimeOffset timestamp, long payloadBytes)
    {
        var day = timestamp.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var candidates = Directory
            .EnumerateFiles(_directory, $"app-{day}-*.log", SearchOption.TopDirectoryOnly)
            .Select(path => new
            {
                Path = path,
                Index = TryParseFileName(Path.GetFileName(path), out _, out var index)
                    ? index
                    : -1,
            })
            .Where(candidate => candidate.Index >= 0)
            .OrderByDescending(candidate => candidate.Index)
            .ToArray();
        var index = candidates.Length == 0 ? 0 : candidates[0].Index;
        var path = Path.Combine(_directory, $"app-{day}-{index}.log");
        if (File.Exists(path) && new FileInfo(path).Length + payloadBytes > _maxBytes)
        {
            path = Path.Combine(_directory, $"app-{day}-{index + 1}.log");
        }

        return path;
    }

    private void PruneExpiredFiles(DateOnly currentDay)
    {
        var earliestRetainedDay = currentDay.AddDays(-_retentionDays);
        foreach (var path in Directory.EnumerateFiles(
                     _directory,
                     "app-*.log",
                     SearchOption.TopDirectoryOnly))
        {
            if (TryParseFileName(Path.GetFileName(path), out var fileDay, out _)
                && fileDay < earliestRetainedDay)
            {
                File.Delete(path);
            }
        }
    }

    private static bool TryParseFileName(
        string fileName,
        out DateOnly day,
        out int index)
    {
        day = default;
        index = default;
        var match = LogFileNamePattern().Match(fileName);
        return match.Success
            && DateOnly.TryParseExact(
                match.Groups["day"].Value,
                "yyyyMMdd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out day)
            && int.TryParse(
                match.Groups["index"].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out index);
    }

    private DateOnly GetCurrentDay() =>
        DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

    [GeneratedRegex(
        "^app-(?<day>[0-9]{8})-(?<index>[0-9]+)\\.log$",
        RegexOptions.CultureInvariant)]
    private static partial Regex LogFileNamePattern();
}

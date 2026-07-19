using System.Runtime.CompilerServices;

namespace SelectionAssistant.Infrastructure.Providers.Streaming;

public sealed record SseEvent(string? EventName, string Data);

public static class SseReader
{
    public static async IAsyncEnumerable<SseEvent> ReadAsync(
        TextReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        string? eventName = null;
        var dataLines = new List<string>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

            if (line is null)
            {
                if (dataLines.Count > 0)
                {
                    yield return new SseEvent(eventName, string.Join('\n', dataLines));
                }

                yield break;
            }

            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    yield return new SseEvent(eventName, string.Join('\n', dataLines));
                }

                eventName = null;
                dataLines.Clear();
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = ReadFieldValue(line, "event:".Length);
                continue;
            }

            if (string.Equals(line, "event", StringComparison.Ordinal))
            {
                eventName = string.Empty;
                continue;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var data = ReadFieldValue(line, "data:".Length);
                if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
                {
                    yield break;
                }

                dataLines.Add(data);
                continue;
            }

            if (string.Equals(line, "data", StringComparison.Ordinal))
            {
                dataLines.Add(string.Empty);
            }
        }
    }

    private static string ReadFieldValue(string line, int valueStart)
    {
        var value = line.AsSpan(valueStart);
        if (!value.IsEmpty && value[0] == ' ')
        {
            value = value[1..];
        }

        return value.ToString();
    }
}

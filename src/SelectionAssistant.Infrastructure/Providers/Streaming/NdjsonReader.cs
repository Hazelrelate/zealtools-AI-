using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SelectionAssistant.Infrastructure.Providers.Streaming;

public static class NdjsonReader
{
    public static async IAsyncEnumerable<JsonElement> ReadAsync(
        TextReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                yield break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonElement element;
            try
            {
                using var document = JsonDocument.Parse(line);
                element = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                throw new ProviderProtocolException();
            }

            yield return element;
        }
    }
}

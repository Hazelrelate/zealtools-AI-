using System.Runtime.CompilerServices;
using System.Text.Json;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Providers.Streaming;

namespace SelectionAssistant.Infrastructure.Providers;

public sealed class GeminiProvider : IChatProvider
{
    private readonly HttpClient _httpClient;
    private readonly ICredentialVault _credentialVault;

    public GeminiProvider(HttpClient httpClient, ICredentialVault credentialVault)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(credentialVault);
        _httpClient = httpClient;
        _credentialVault = credentialVault;
    }

    public ProviderKind Kind => ProviderKind.Gemini;

    public IAsyncEnumerable<ProviderDelta> StreamAsync(
        ProviderProfile profile,
        ProviderRequest request,
        CancellationToken cancellationToken) =>
        ProviderAdapterSupport.MapErrors(
            StreamCoreAsync(profile, request, cancellationToken),
            Kind,
            cancellationToken);

    public Task<ConnectionTestResult> TestConnectionAsync(
        ProviderProfile profile,
        CancellationToken cancellationToken) =>
        ProviderAdapterSupport.TestConnectionAsync(this, profile, cancellationToken);

    private async IAsyncEnumerable<ProviderDelta> StreamCoreAsync(
        ProviderProfile profile,
        ProviderRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProviderAdapterSupport.ValidateForKind(profile, Kind);
        var secret = await ProviderAdapterSupport.ReadRequiredSecretAsync(
                _credentialVault,
                profile,
                cancellationToken)
            .ConfigureAwait(false);
        var payload = BuildPayload(request);
        var relativePath =
            $"models/{Uri.EscapeDataString(request.Model)}:streamGenerateContent" +
            $"?alt=sse&key={Uri.EscapeDataString(secret)}";
        using var httpRequest = ProviderAdapterSupport.CreateJsonPost(
            ProviderAdapterSupport.Endpoint(profile.BaseUri, relativePath),
            payload);
        using var response = await _httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(stream);

        await foreach (var item in SseReader.ReadAsync(reader, cancellationToken))
        {
            using var document = JsonDocument.Parse(item.Data);
            if (!document.RootElement.TryGetProperty("candidates", out var candidates) ||
                candidates.ValueKind != JsonValueKind.Array)
            {
                throw new ProviderProtocolException();
            }

            foreach (var candidate in candidates.EnumerateArray())
            {
                if (!candidate.TryGetProperty("content", out var content) ||
                    !content.TryGetProperty("parts", out var parts) ||
                    parts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var part in parts.EnumerateArray())
                {
                    if (!part.TryGetProperty("text", out var textElement))
                    {
                        continue;
                    }

                    if (textElement.ValueKind != JsonValueKind.String)
                    {
                        throw new ProviderProtocolException();
                    }

                    var text = textElement.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        yield return new ProviderDelta(text);
                    }
                }
            }
        }
    }

    private static Dictionary<string, object?> BuildPayload(ProviderRequest request)
    {
        var payload = new Dictionary<string, object?>
        {
            ["contents"] = request.Messages
                .Where(turn => turn.Role != ChatRole.System)
                .Select(turn => (object)new
                {
                    role = turn.Role == ChatRole.Assistant ? "model" : "user",
                    parts = new[] { new { text = turn.Content } },
                })
                .ToArray(),
        };

        var systemText = string.Join(
            "\n",
            request.Messages
                .Where(turn => turn.Role == ChatRole.System)
                .Select(turn => turn.Content));
        if (!string.IsNullOrEmpty(systemText))
        {
            payload["systemInstruction"] = new
            {
                parts = new[] { new { text = systemText } },
            };
        }

        if (request.MaxOutputTokens is not null)
        {
            payload["generationConfig"] = new
            {
                maxOutputTokens = request.MaxOutputTokens.Value,
            };
        }

        return payload;
    }
}

using System.Runtime.CompilerServices;
using System.Text.Json;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Providers.Streaming;

namespace SelectionAssistant.Infrastructure.Providers;

public sealed class OpenAiCompatibleProvider : IChatProvider
{
    private readonly HttpClient _httpClient;
    private readonly ICredentialVault _credentialVault;

    public OpenAiCompatibleProvider(
        HttpClient httpClient,
        ICredentialVault credentialVault,
        ProviderKind kind)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(credentialVault);
        if (kind is not ProviderKind.DeepSeek and not ProviderKind.OpenAiCompatible)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind),
                kind,
                "兼容适配器只支持 DeepSeek 或 OpenAiCompatible");
        }

        _httpClient = httpClient;
        _credentialVault = credentialVault;
        Kind = kind;
    }

    public ProviderKind Kind { get; }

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
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = ProviderAdapterSupport.Messages(request),
            ["stream"] = true,
        };
        if (request.MaxOutputTokens is not null)
        {
            payload["max_tokens"] = request.MaxOutputTokens.Value;
        }

        using var httpRequest = ProviderAdapterSupport.CreateJsonPost(
            ProviderAdapterSupport.ChatCompletionsEndpoint(profile.BaseUri),
            payload);
        ProviderAdapterSupport.SetBearer(httpRequest, secret);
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
            if (!document.RootElement.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array)
            {
                throw new ProviderProtocolException();
            }

            // OpenAI-compatible APIs may send a usage-only terminal chunk.
            if (choices.GetArrayLength() == 0)
            {
                continue;
            }

            var choice = choices[0];
            if (!choice.TryGetProperty("delta", out var delta) ||
                !delta.TryGetProperty("content", out var content) ||
                content.ValueKind == JsonValueKind.Null)
            {
                // DeepSeek thinking-mode chunks can contain only
                // reasoning_content while final answer content is null.
                continue;
            }

            if (content.ValueKind != JsonValueKind.String)
            {
                throw new ProviderProtocolException();
            }

            var text = content.GetString();
            if (!string.IsNullOrEmpty(text))
            {
                yield return new ProviderDelta(text);
            }
        }
    }
}

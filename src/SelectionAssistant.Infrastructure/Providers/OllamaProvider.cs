using System.Runtime.CompilerServices;
using System.Text.Json;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Providers.Streaming;

namespace SelectionAssistant.Infrastructure.Providers;

public sealed class OllamaProvider : IChatProvider
{
    private readonly HttpClient _httpClient;

    public OllamaProvider(HttpClient httpClient, ICredentialVault credentialVault)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(credentialVault);
        _httpClient = httpClient;
    }

    public ProviderKind Kind => ProviderKind.Ollama;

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
        var payload = new Dictionary<string, object?>
        {
            ["model"] = request.Model,
            ["messages"] = ProviderAdapterSupport.Messages(request),
            ["stream"] = true,
        };
        if (request.MaxOutputTokens is not null)
        {
            payload["options"] = new { num_predict = request.MaxOutputTokens.Value };
        }

        using var httpRequest = ProviderAdapterSupport.CreateJsonPost(
            ProviderAdapterSupport.Endpoint(profile.BaseUri, "api/chat"),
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

        await foreach (var item in NdjsonReader.ReadAsync(reader, cancellationToken))
        {
            if (item.TryGetProperty("done", out var doneElement) &&
                doneElement.ValueKind == JsonValueKind.True)
            {
                yield break;
            }

            if (!item.TryGetProperty("message", out var message) ||
                !message.TryGetProperty("content", out var content) ||
                content.ValueKind != JsonValueKind.String)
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

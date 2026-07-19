using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;

namespace SelectionAssistant.Infrastructure.Providers;

public static class ProviderProfileValidator
{
    public static void Validate(ProviderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (string.IsNullOrWhiteSpace(profile.DisplayName))
        {
            throw new ProviderConfigurationException("模型显示名称不能为空");
        }

        if (string.IsNullOrWhiteSpace(profile.Model))
        {
            throw new ProviderConfigurationException("模型名称不能为空");
        }

        if (profile.BaseUri is null ||
            !profile.BaseUri.IsAbsoluteUri ||
            (profile.BaseUri.Scheme != Uri.UriSchemeHttp &&
             profile.BaseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ProviderConfigurationException("模型地址必须是有效的 HTTP 或 HTTPS 地址");
        }

        if (!profile.BaseUri.IsLoopback && profile.BaseUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ProviderConfigurationException("非本机模型地址必须使用 HTTPS");
        }

        if (!string.IsNullOrEmpty(profile.BaseUri.Query) ||
            !string.IsNullOrEmpty(profile.BaseUri.Fragment))
        {
            throw new ProviderConfigurationException("模型基础地址不能包含查询参数或片段");
        }

        if (profile.Kind == ProviderKind.Ollama && !profile.BaseUri.IsLoopback)
        {
            throw new ProviderConfigurationException("Ollama 只能连接本机回环地址");
        }

        if (profile.Kind != ProviderKind.Ollama &&
            string.IsNullOrWhiteSpace(profile.CredentialTarget))
        {
            throw new ProviderConfigurationException("模型凭据目标不能为空");
        }
    }
}

public static class ProviderHttpClientFactory
{
    public static HttpClientHandler CreateHandler() => new()
    {
        UseProxy = true,
        Proxy = null,
    };

    public static HttpClient CreateClient() => new(CreateHandler(), disposeHandler: true);
}

internal static class ProviderAdapterSupport
{
    public static void ValidateForKind(ProviderProfile profile, ProviderKind expectedKind)
    {
        ProviderProfileValidator.Validate(profile);
        if (profile.Kind != expectedKind)
        {
            throw new ProviderConfigurationException("模型配置类型与适配器不匹配");
        }
    }

    public static async Task<string> ReadRequiredSecretAsync(
        ICredentialVault credentialVault,
        ProviderProfile profile,
        CancellationToken cancellationToken)
    {
        var secret = await credentialVault.ReadAsync(
                profile.CredentialTarget,
                cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new ProviderConfigurationException("未找到模型 API Key");
        }

        return secret;
    }

    public static HttpRequestMessage CreateJsonPost(Uri requestUri, object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        return new(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }

    public static Uri Endpoint(Uri baseUri, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (relativePath.StartsWith('/'))
        {
            throw new ProviderConfigurationException("模型请求相对路径不能以斜杠开头");
        }

        if (!string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
        {
            throw new ProviderConfigurationException("模型基础地址不能包含查询参数或片段");
        }

        var normalizedBase = baseUri.AbsoluteUri.EndsWith('/')
            ? baseUri
            : new Uri(baseUri.AbsoluteUri + '/', UriKind.Absolute);
        return new Uri(normalizedBase, relativePath);
    }

    public static Uri ChatCompletionsEndpoint(Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
        {
            throw new ProviderConfigurationException("模型基础地址不能包含查询参数或片段");
        }

        var path = baseUri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            var builder = new UriBuilder(baseUri)
            {
                Path = path,
            };
            return builder.Uri;
        }

        return Endpoint(baseUri, "chat/completions");
    }

    public static void SetBearer(HttpRequestMessage request, string secret) =>
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);

    public static object[] Messages(ProviderRequest request) =>
        request.Messages
            .Select(turn => (object)new
            {
                role = Role(turn.Role),
                content = turn.Content,
            })
            .ToArray();

    public static string Role(ChatRole role) => role switch
    {
        ChatRole.System => "system",
        ChatRole.User => "user",
        ChatRole.Assistant => "assistant",
        _ => throw new ProviderConfigurationException("对话角色无效"),
    };

    public static IAsyncEnumerable<ProviderDelta> MapErrors(
        IAsyncEnumerable<ProviderDelta> source,
        ProviderKind kind,
        CancellationToken cancellationToken) =>
        MapErrorsCore(source, kind, cancellationToken);

    public static async Task<ConnectionTestResult> TestConnectionAsync(
        IChatProvider provider,
        ProviderProfile profile,
        CancellationToken cancellationToken)
    {
        using var internalCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        var request = new ProviderRequest(
            profile.Model,
            [new ConversationTurn(ChatRole.User, "Reply with exactly OK.")],
            256);

        try
        {
            await foreach (var delta in provider.StreamAsync(
                               profile,
                               request,
                               internalCancellation.Token))
            {
                if (string.IsNullOrWhiteSpace(delta.Text))
                {
                    continue;
                }

                await internalCancellation.CancelAsync().ConfigureAwait(false);
                return new ConnectionTestResult(true, null);
            }

            var invalid = ProviderErrorMapper.Map(
                new ProviderProtocolException(),
                provider.Kind,
                cancellationToken);
            return new ConnectionTestResult(false, invalid.Failure);
        }
        catch (ProviderException exception)
        {
            return new ConnectionTestResult(false, exception.Failure);
        }
    }

    private static async IAsyncEnumerable<ProviderDelta> MapErrorsCore(
        IAsyncEnumerable<ProviderDelta> source,
        ProviderKind kind,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var enumerator = source.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            ProviderDelta current;
            try
            {
                if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                {
                    yield break;
                }

                current = enumerator.Current;
            }
            catch (ProviderConfigurationException)
            {
                throw;
            }
            catch (ProviderException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw ProviderErrorMapper.Map(exception, kind, cancellationToken);
            }

            yield return current;
        }
    }
}

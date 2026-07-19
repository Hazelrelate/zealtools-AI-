using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Providers;

namespace SelectionAssistant.Infrastructure.Tests.Providers;

[TestClass]
public sealed class ProviderAdapterTests
{
    private const string Secret = "sk-test";
    private static readonly string[] ExpectedGreeting = ["你", "好"];
    private static readonly string[] ExpectedFirstDelta = ["你"];
    private static readonly string[] ExpectedOk = ["OK"];

    [TestMethod]
    public async Task OpenAiResponses_UsesResponsesEndpoint_AndReadsOutputTextDelta()
    {
        var handler = RecordingHttpMessageHandler.FromFixture("openai-responses.sse");
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));

        var text = await provider.StreamAsync(
                Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
                Request(),
                CancellationToken.None)
            .Select(delta => delta.Text)
            .ToListAsync();

        Assert.AreEqual("https://api.openai.com/v1/responses", handler.LastRequestUri!.ToString());
        Assert.AreEqual("Bearer sk-test", handler.LastAuthorization);
        CollectionAssert.AreEqual(ExpectedGreeting, text);
        AssertJson(handler.LastBody!, root =>
        {
            Assert.AreEqual("test-model", root.GetProperty("model").GetString());
            Assert.IsTrue(root.GetProperty("stream").GetBoolean());
            Assert.AreEqual("user", root.GetProperty("input")[0].GetProperty("role").GetString());
        });
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow(
        ProviderKind.OpenAi,
        "https://api.openai.com/custom/v1",
        "https://api.openai.com/custom/v1/responses",
        "openai-responses.sse")]
    [DataRow(
        ProviderKind.Gemini,
        "https://generativelanguage.googleapis.com/custom/v1beta",
        "https://generativelanguage.googleapis.com/custom/v1beta/models/test-model:streamGenerateContent?alt=sse&key=sk-test",
        "gemini.sse")]
    [DataRow(
        ProviderKind.DeepSeek,
        "https://api.deepseek.com/custom/v1",
        "https://api.deepseek.com/custom/v1/chat/completions",
        "openai-chat.sse")]
    [DataRow(
        ProviderKind.Ollama,
        "http://127.0.0.1:11434/custom/v1",
        "http://127.0.0.1:11434/custom/v1/api/chat",
        "ollama.ndjson")]
    public async Task BaseUriWithoutTrailingSlash_PreservesEveryProtocolPathPrefix(
        ProviderKind kind,
        string baseUri,
        string expectedUri,
        string fixture)
    {
        var mediaType = kind == ProviderKind.Ollama
            ? "application/x-ndjson"
            : "text/event-stream";
        var handler = RecordingHttpMessageHandler.FromFixture(fixture, mediaType);
        var vault = new StubCredentialVault(kind == ProviderKind.Ollama ? null : Secret);
        IChatProvider provider = kind switch
        {
            ProviderKind.OpenAi => new OpenAiResponsesProvider(new HttpClient(handler), vault),
            ProviderKind.Gemini => new GeminiProvider(new HttpClient(handler), vault),
            ProviderKind.DeepSeek => new OpenAiCompatibleProvider(
                new HttpClient(handler),
                vault,
                ProviderKind.DeepSeek),
            ProviderKind.Ollama => new OllamaProvider(new HttpClient(handler), vault),
            _ => throw new InvalidOperationException("Unexpected test provider kind."),
        };

        await provider.StreamAsync(
                Profile(
                    kind,
                    baseUri,
                    credentialTarget: kind == ProviderKind.Ollama ? string.Empty : "credential-target"),
                Request(),
                CancellationToken.None)
            .ToListAsync();

        Assert.AreEqual(expectedUri, handler.LastRequestUri!.ToString());
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow("https://api.openai.com/v1?tenant=secret")]
    [DataRow("https://api.openai.com/v1#fragment")]
    public async Task BaseUriWithQueryOrFragment_IsRejectedBeforeSending(string baseUri)
    {
        var handler = RecordingHttpMessageHandler.FromFixture("openai-responses.sse");
        var provider = new OpenAiResponsesProvider(
            new HttpClient(handler),
            new StubCredentialVault(Secret));

        await Assert.ThrowsExactlyAsync<ProviderConfigurationException>(async () =>
            await provider.StreamAsync(
                    Profile(ProviderKind.OpenAi, baseUri),
                    Request(),
                    CancellationToken.None)
                .ToListAsync());

        Assert.AreEqual(0, handler.RequestCount);
    }

    [TestMethod]
    public void ProviderHttpClientFactory_UsesWindowsSystemProxy()
    {
        using var handler = ProviderHttpClientFactory.CreateHandler();

        Assert.IsTrue(handler.UseProxy);
        Assert.IsNull(handler.Proxy);

        using var client = ProviderHttpClientFactory.CreateClient();
        Assert.IsNotNull(client);
    }

    [TestMethod]
    [DataRow(ProviderKind.DeepSeek, "https://api.deepseek.com/v1/")]
    [DataRow(ProviderKind.OpenAiCompatible, "https://example.test/custom/v1/")]
    public async Task OpenAiCompatible_UsesChatCompletionsEndpoint_ForBothSupportedKinds(
        ProviderKind kind,
        string baseUri)
    {
        var handler = RecordingHttpMessageHandler.FromFixture("openai-chat.sse");
        var provider = new OpenAiCompatibleProvider(
            new HttpClient(handler),
            new StubCredentialVault(Secret),
            kind);

        var text = await provider.StreamAsync(
                Profile(kind, baseUri),
                Request(),
                CancellationToken.None)
            .Select(delta => delta.Text)
            .ToListAsync();

        Assert.AreEqual(baseUri + "chat/completions", handler.LastRequestUri!.ToString());
        Assert.AreEqual("Bearer sk-test", handler.LastAuthorization);
        CollectionAssert.AreEqual(ExpectedGreeting, text);
        AssertJson(handler.LastBody!, root =>
        {
            Assert.IsTrue(root.GetProperty("stream").GetBoolean());
            Assert.AreEqual("user", root.GetProperty("messages")[0].GetProperty("role").GetString());
            Assert.AreEqual("请问好", root.GetProperty("messages")[0].GetProperty("content").GetString());
        });
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    [DataRow("https://api.deepseek.com/chat/completions", "https://api.deepseek.com/chat/completions")]
    [DataRow("https://api.deepseek.com/chat/completions/", "https://api.deepseek.com/chat/completions")]
    [DataRow("https://api.deepseek.com/v1/chat/completions", "https://api.deepseek.com/v1/chat/completions")]
    public async Task OpenAiCompatible_AcceptsFullChatCompletionsEndpoint(
        string configuredUri,
        string expectedUri)
    {
        var handler = RecordingHttpMessageHandler.FromFixture("openai-chat.sse");
        var provider = new OpenAiCompatibleProvider(
            new HttpClient(handler),
            new StubCredentialVault(Secret),
            ProviderKind.DeepSeek);

        await provider.StreamAsync(
                Profile(ProviderKind.DeepSeek, configuredUri),
                Request(),
                CancellationToken.None)
            .ToListAsync();

        Assert.AreEqual(expectedUri, handler.LastRequestUri!.ToString());
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    public async Task DeepSeek_IgnoresThinkingAndUsageChunks_ThenReadsFinalContent()
    {
        const string response =
            "data: {\"choices\":[{\"delta\":{\"content\":null,\"reasoning_content\":\"internal\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"OK\",\"reasoning_content\":null}}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"total_tokens\":3}}\n\n" +
            "data: [DONE]\n\n";
        var handler = RecordingHttpMessageHandler.FromText(response, "text/event-stream");
        var provider = new OpenAiCompatibleProvider(
            new HttpClient(handler),
            new StubCredentialVault(Secret),
            ProviderKind.DeepSeek);

        var text = await provider.StreamAsync(
                Profile(ProviderKind.DeepSeek, "https://api.deepseek.com/"),
                Request(),
                CancellationToken.None)
            .Select(delta => delta.Text)
            .ToListAsync();

        CollectionAssert.AreEqual(ExpectedOk, text);
    }

    [TestMethod]
    public void OpenAiCompatible_RejectsUnrelatedKindAtConstruction()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new OpenAiCompatibleProvider(
                new HttpClient(new RecordingHttpMessageHandler()),
                new StubCredentialVault(Secret),
                ProviderKind.Gemini));
    }

    [TestMethod]
    public async Task Gemini_UsesModelSseEndpoint_KeyQuery_AndReadsCandidateParts()
    {
        var handler = RecordingHttpMessageHandler.FromFixture("gemini.sse");
        var provider = new GeminiProvider(new HttpClient(handler), new StubCredentialVault(Secret));

        var text = await provider.StreamAsync(
                Profile(ProviderKind.Gemini, "https://generativelanguage.googleapis.com/v1beta/"),
                Request(),
                CancellationToken.None)
            .Select(delta => delta.Text)
            .ToListAsync();

        Assert.AreEqual(
            "https://generativelanguage.googleapis.com/v1beta/models/test-model:streamGenerateContent?alt=sse&key=sk-test",
            handler.LastRequestUri!.ToString());
        Assert.IsNull(handler.LastAuthorization);
        CollectionAssert.AreEqual(ExpectedGreeting, text);
        AssertJson(handler.LastBody!, root =>
        {
            Assert.AreEqual("user", root.GetProperty("contents")[0].GetProperty("role").GetString());
            Assert.AreEqual(
                "请问好",
                root.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString());
        });
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    public async Task Ollama_UsesLocalChatEndpoint_WithoutAuthentication_AndReadsNdjson()
    {
        var handler = RecordingHttpMessageHandler.FromFixture("ollama.ndjson", "application/x-ndjson");
        var provider = new OllamaProvider(new HttpClient(handler), new StubCredentialVault(null));

        var text = await provider.StreamAsync(
                Profile(ProviderKind.Ollama, "http://127.0.0.1:11434/", credentialTarget: string.Empty),
                Request(),
                CancellationToken.None)
            .Select(delta => delta.Text)
            .ToListAsync();

        Assert.AreEqual("http://127.0.0.1:11434/api/chat", handler.LastRequestUri!.ToString());
        Assert.IsNull(handler.LastAuthorization);
        CollectionAssert.AreEqual(ExpectedGreeting, text);
        AssertJson(handler.LastBody!, root =>
        {
            Assert.AreEqual("test-model", root.GetProperty("model").GetString());
            Assert.IsTrue(root.GetProperty("stream").GetBoolean());
        });
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    public async Task Ollama_RejectsNonLoopbackBeforeSending()
    {
        var handler = RecordingHttpMessageHandler.FromFixture("ollama.ndjson");
        var provider = new OllamaProvider(new HttpClient(handler), new StubCredentialVault(null));

        await Assert.ThrowsExactlyAsync<ProviderConfigurationException>(async () =>
            await provider.StreamAsync(
                    Profile(
                        ProviderKind.Ollama,
                        "http://192.168.1.2:11434/",
                        credentialTarget: string.Empty),
                    Request(),
                    CancellationToken.None)
                .ToListAsync());

        Assert.AreEqual(0, handler.RequestCount);
    }

    [TestMethod]
    public async Task OnlineProvider_RejectsNonHttpsBeforeReadingCredentialOrSending()
    {
        var handler = RecordingHttpMessageHandler.FromFixture("openai-chat.sse");
        var vault = new StubCredentialVault(Secret);
        var provider = new OpenAiCompatibleProvider(new HttpClient(handler), vault, ProviderKind.OpenAiCompatible);

        await Assert.ThrowsExactlyAsync<ProviderConfigurationException>(async () =>
            await provider.StreamAsync(
                    Profile(ProviderKind.OpenAiCompatible, "http://example.test/v1/"),
                    Request(),
                    CancellationToken.None)
                .ToListAsync());

        Assert.AreEqual(0, handler.RequestCount);
        Assert.AreEqual(0, vault.ReadCount);
    }

    [TestMethod]
    public async Task CancellationDuringRequest_IsCancelledRatherThanTimeout()
    {
        var handler = RecordingHttpMessageHandler.BlockUntilCancelled();
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));
        using var cancellation = new CancellationTokenSource();

        var pending = provider.StreamAsync(
                Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
                Request(),
                cancellation.Token)
            .ToListAsync()
            .AsTask();
        await handler.WaitForRequestAsync();
        await cancellation.CancelAsync();

        var error = await Assert.ThrowsExactlyAsync<ProviderException>(async () => await pending);
        Assert.AreEqual(ProviderFailureKind.Cancelled, error.Failure.Kind);
        Assert.AreEqual(1, handler.RequestCount);
    }

    [TestMethod]
    public async Task InterruptedStream_YieldsExistingDelta_ThenThrowsSanitizedFailure()
    {
        const string firstEvent =
            "event: response.output_text.delta\n" +
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"你\"}\n\n";
        var handler = RecordingHttpMessageHandler.FromInterruptedStream(firstEvent, "wire-secret");
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));
        var deltas = new List<string>();

        var error = await Assert.ThrowsExactlyAsync<ProviderException>(async () =>
        {
            await foreach (var delta in provider.StreamAsync(
                               Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
                               Request(),
                               CancellationToken.None))
            {
                deltas.Add(delta.Text);
            }
        });

        CollectionAssert.AreEqual(ExpectedFirstDelta, deltas);
        Assert.DoesNotContain("wire-secret", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, error.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(401, ProviderFailureKind.Authentication)]
    [DataRow(404, ProviderFailureKind.ModelNotFound)]
    [DataRow(429, ProviderFailureKind.RateLimited)]
    public async Task TestConnection_MapsHttpStatus(int statusCode, ProviderFailureKind expected)
    {
        var handler = RecordingHttpMessageHandler.FromStatus((HttpStatusCode)statusCode);
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));

        var result = await provider.TestConnectionAsync(
            Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
            CancellationToken.None);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(expected, result.Failure!.Kind);
        Assert.AreEqual(1, handler.RequestCount);
        Assert.DoesNotContain(Secret, result.Failure.UserMessage, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task TestConnection_MapsUnreachableAddress()
    {
        var handler = RecordingHttpMessageHandler.Throwing(new HttpRequestException("wire-secret"));
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));

        var result = await provider.TestConnectionAsync(
            Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.Unreachable, result.Failure!.Kind);
        Assert.DoesNotContain("wire-secret", result.Failure.UserMessage, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task TestConnection_MapsInvalidResponse()
    {
        var handler = RecordingHttpMessageHandler.FromText("data: {\n\n", "text/event-stream");
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));

        var result = await provider.TestConnectionAsync(
            Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.InvalidResponse, result.Failure!.Kind);
    }

    [TestMethod]
    public async Task OllamaTestConnection_MapsConnectionRefusedToLocalUnavailable()
    {
        var source = new HttpRequestException(
            "wire-secret",
            new SocketException((int)SocketError.ConnectionRefused));
        var handler = RecordingHttpMessageHandler.Throwing(source);
        var provider = new OllamaProvider(new HttpClient(handler), new StubCredentialVault(null));

        var result = await provider.TestConnectionAsync(
            Profile(
                ProviderKind.Ollama,
                "http://localhost:11434/",
                credentialTarget: string.Empty),
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.LocalServiceUnavailable, result.Failure!.Kind);
        Assert.DoesNotContain("wire-secret", result.Failure.UserMessage, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task TestConnection_SendsMinimalPromptAndStopsAfterFirstNonEmptyDelta()
    {
        var handler = RecordingHttpMessageHandler.FromText(
            "event: response.output_text.delta\n" +
            "data: {\"delta\":\"OK\"}\n\n" +
            "event: response.output_text.delta\n" +
            "data: {\"delta\":\"ignored\"}\n\n",
            "text/event-stream");
        var provider = new OpenAiResponsesProvider(new HttpClient(handler), new StubCredentialVault(Secret));

        var result = await provider.TestConnectionAsync(
            Profile(ProviderKind.OpenAi, "https://api.openai.com/v1/"),
            CancellationToken.None);

        Assert.IsTrue(result.Success);
        Assert.IsNull(result.Failure);
        AssertJson(handler.LastBody!, root =>
        {
            Assert.AreEqual(256, root.GetProperty("max_output_tokens").GetInt32());
            Assert.AreEqual(
                "Reply with exactly OK.",
                root.GetProperty("input")[0].GetProperty("content").GetString());
        });
    }

    private static ProviderProfile Profile(
        ProviderKind kind,
        string baseUri,
        string credentialTarget = "credential-target") =>
        new(
            Guid.NewGuid(),
            kind.ToString(),
            kind,
            new Uri(baseUri),
            "test-model",
            credentialTarget,
            true);

    private static ProviderRequest Request() =>
        new("test-model", [new ConversationTurn(ChatRole.User, "请问好")], 32);

    private static void AssertJson(string json, Action<JsonElement> assertion)
    {
        using var document = JsonDocument.Parse(json);
        assertion(document.RootElement);
    }
}

internal sealed class StubCredentialVault(string? secret) : ICredentialVault
{
    public int ReadCount { get; private set; }

    public Task WriteAsync(string target, string value, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<string?> ReadAsync(string target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ReadCount++;
        return Task.FromResult(secret);
    }

    public Task DeleteAsync(string target, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task DeleteAllAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class RecordingHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responseFactory;
    private readonly TaskCompletionSource _requestReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public RecordingHttpMessageHandler()
        : this((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)))
    {
    }

    private RecordingHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responseFactory)
    {
        _responseFactory = responseFactory;
    }

    public int RequestCount { get; private set; }

    public Uri? LastRequestUri { get; private set; }

    public string? LastAuthorization { get; private set; }

    public string? LastBody { get; private set; }

    public static RecordingHttpMessageHandler FromFixture(
        string name,
        string mediaType = "text/event-stream") =>
        FromText(File.ReadAllText(FindFixture(name), Encoding.UTF8), mediaType);

    public static RecordingHttpMessageHandler FromText(string text, string mediaType) =>
        new((_, _) => Task.FromResult(Response(text, mediaType)));

    public static RecordingHttpMessageHandler FromStatus(HttpStatusCode statusCode) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)));

    public static RecordingHttpMessageHandler Throwing(HttpRequestException exception) =>
        new((_, _) => Task.FromException<HttpResponseMessage>(exception));

    public static RecordingHttpMessageHandler BlockUntilCancelled() =>
        new(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The cancellation wait unexpectedly completed.");
        });

    public static RecordingHttpMessageHandler FromInterruptedStream(
        string firstPayload,
        string sensitiveFailureText) =>
        new((_, _) =>
        {
            var content = new StreamContent(new ThrowAfterPayloadStream(
                Encoding.UTF8.GetBytes(firstPayload),
                sensitiveFailureText));
            content.Headers.ContentType = new("text/event-stream");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        });

    public Task WaitForRequestAsync() => _requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

    public override string ToString() => $"Recorded HTTP requests: {RequestCount}";

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        RequestCount++;
        LastRequestUri = request.RequestUri;
        LastAuthorization = request.Headers.Authorization?.ToString();
        LastBody = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);
        _requestReceived.TrySetResult();
        return await _responseFactory(request, cancellationToken);
    }

    private static HttpResponseMessage Response(string text, string mediaType)
    {
        var content = new StringContent(text, Encoding.UTF8, mediaType);
        return new(HttpStatusCode.OK) { Content = content };
    }

    private static string FindFixture(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "Fixtures", name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Provider fixture was not found.", name);
    }

    private sealed class ThrowAfterPayloadStream(byte[] payload, string failureText) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => payload.Length;
        public override long Position { get => _offset; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_offset >= payload.Length)
            {
                throw new IOException(failureText);
            }

            var length = Math.Min(buffer.Length, payload.Length - _offset);
            payload.AsSpan(_offset, length).CopyTo(buffer);
            _offset += length;
            return length;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

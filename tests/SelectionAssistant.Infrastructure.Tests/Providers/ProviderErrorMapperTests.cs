using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Infrastructure.Providers;

namespace SelectionAssistant.Infrastructure.Tests.Providers;

[TestClass]
public sealed class ProviderErrorMapperTests
{
    [TestMethod]
    [DataRow(401, ProviderFailureKind.Authentication, "模型服务鉴权失败，请检查 API Key")]
    [DataRow(403, ProviderFailureKind.Authentication, "模型服务鉴权失败，请检查 API Key")]
    [DataRow(404, ProviderFailureKind.ModelNotFound, "未找到指定模型，请检查模型名称")]
    [DataRow(408, ProviderFailureKind.Timeout, "模型请求超时，请重试")]
    [DataRow(429, ProviderFailureKind.RateLimited, "请求过于频繁，请稍后重试")]
    [DataRow(500, ProviderFailureKind.Unreachable, "无法连接到模型服务")]
    public void Map_HttpStatus_ProducesExpectedFailure(
        int statusCode,
        ProviderFailureKind expectedKind,
        string expectedMessage)
    {
        const string rawServerPayload = "server-secret-payload";
        var source = new HttpRequestException(
            rawServerPayload,
            inner: null,
            (HttpStatusCode)statusCode);

        var mapped = ProviderErrorMapper.Map(
            source,
            ProviderKind.OpenAi,
            CancellationToken.None);

        Assert.AreEqual(expectedKind, mapped.Failure.Kind);
        Assert.AreEqual(expectedMessage, mapped.Failure.UserMessage);
        Assert.AreEqual(statusCode, mapped.Failure.StatusCode);
        Assert.AreEqual(expectedMessage, mapped.Message);
        Assert.IsNull(mapped.InnerException);
        Assert.DoesNotContain(rawServerPayload, mapped.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void Map_TaskCanceledWithoutUserCancellation_IsTimeout()
    {
        var mapped = ProviderErrorMapper.Map(
            new TaskCanceledException("raw-timeout-detail"),
            ProviderKind.Gemini,
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.Timeout, mapped.Failure.Kind);
        Assert.AreEqual("模型请求超时，请重试", mapped.Message);
        Assert.IsNull(mapped.Failure.StatusCode);
        Assert.DoesNotContain("raw-timeout-detail", mapped.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void Map_WhenCallerTokenIsCancelled_IsCancelledRegardlessOfSourceException()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var mapped = ProviderErrorMapper.Map(
            new HttpRequestException(
                "raw-auth-detail",
                inner: null,
                HttpStatusCode.Unauthorized),
            ProviderKind.OpenAi,
            cancellation.Token);

        Assert.AreEqual(ProviderFailureKind.Cancelled, mapped.Failure.Kind);
        Assert.AreEqual("请求已取消", mapped.Message);
        Assert.IsNull(mapped.Failure.StatusCode);
        Assert.DoesNotContain("raw-auth-detail", mapped.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void Map_ConnectionRefusedForOllama_IsLocalServiceUnavailable()
    {
        var source = new HttpRequestException(
            "raw-local-detail",
            new SocketException((int)SocketError.ConnectionRefused));

        var mapped = ProviderErrorMapper.Map(
            source,
            ProviderKind.Ollama,
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.LocalServiceUnavailable, mapped.Failure.Kind);
        Assert.AreEqual("本地 Ollama 服务未启动或无法连接", mapped.Message);
        Assert.DoesNotContain("raw-local-detail", mapped.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void Map_ConnectionRefusedForOnlineProvider_RemainsUnreachable()
    {
        var source = new HttpRequestException(
            "raw-online-detail",
            new SocketException((int)SocketError.ConnectionRefused));

        var mapped = ProviderErrorMapper.Map(
            source,
            ProviderKind.DeepSeek,
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.Unreachable, mapped.Failure.Kind);
        Assert.AreEqual("无法连接到模型服务", mapped.Message);
    }

    [TestMethod]
    public void Map_ProtocolAndJsonErrors_AreInvalidResponse()
    {
        var protocol = ProviderErrorMapper.Map(
            new ProviderProtocolException(),
            ProviderKind.OpenAiCompatible,
            CancellationToken.None);
        var json = ProviderErrorMapper.Map(
            new JsonException("raw-json-payload"),
            ProviderKind.Gemini,
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.InvalidResponse, protocol.Failure.Kind);
        Assert.AreEqual(ProviderFailureKind.InvalidResponse, json.Failure.Kind);
        Assert.AreEqual("模型返回了无法解析的数据", protocol.Message);
        Assert.AreEqual("模型返回了无法解析的数据", json.Message);
        Assert.DoesNotContain("raw-json-payload", json.ToString(), StringComparison.Ordinal);
    }

    [TestMethod]
    public void Map_UnknownException_IsUnknownWithoutSourceText()
    {
        const string sensitiveText = "raw-unknown-secret";

        var mapped = ProviderErrorMapper.Map(
            new InvalidOperationException(sensitiveText),
            ProviderKind.OpenAi,
            CancellationToken.None);

        Assert.AreEqual(ProviderFailureKind.Unknown, mapped.Failure.Kind);
        Assert.AreEqual("模型请求失败", mapped.Message);
        Assert.IsNull(mapped.Failure.StatusCode);
        Assert.DoesNotContain(sensitiveText, mapped.ToString(), StringComparison.Ordinal);
    }
}

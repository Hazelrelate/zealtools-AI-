using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SelectionAssistant.Core.Providers;

namespace SelectionAssistant.Infrastructure.Providers;

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Protocol failures expose one fixed sanitized message and never retain response payloads.")]
public sealed class ProviderProtocolException : Exception
{
    public ProviderProtocolException()
        : base("模型返回了无法解析的数据")
    {
    }
}

public static class ProviderErrorMapper
{
    public static ProviderException Map(
        Exception exception,
        ProviderKind providerKind,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (cancellationToken.IsCancellationRequested)
        {
            return Create(ProviderFailureKind.Cancelled, "请求已取消");
        }

        return exception switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                httpException => Create(
                    ProviderFailureKind.Authentication,
                    "模型服务鉴权失败，请检查 API Key",
                    httpException.StatusCode),
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } httpException => Create(
                ProviderFailureKind.ModelNotFound,
                "未找到指定模型，请检查模型名称",
                httpException.StatusCode),
            HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout } httpException => Create(
                ProviderFailureKind.Timeout,
                "模型请求超时，请重试",
                httpException.StatusCode),
            HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } httpException => Create(
                ProviderFailureKind.RateLimited,
                "请求过于频繁，请稍后重试",
                httpException.StatusCode),
            TaskCanceledException => Create(
                ProviderFailureKind.Timeout,
                "模型请求超时，请重试"),
            ProviderProtocolException or JsonException => Create(
                ProviderFailureKind.InvalidResponse,
                "模型返回了无法解析的数据"),
            HttpRequestException httpException
                when providerKind == ProviderKind.Ollama && IsConnectionRefused(httpException) => Create(
                    ProviderFailureKind.LocalServiceUnavailable,
                    "本地 Ollama 服务未启动或无法连接",
                    httpException.StatusCode),
            HttpRequestException httpException => Create(
                ProviderFailureKind.Unreachable,
                "无法连接到模型服务",
                httpException.StatusCode),
            _ => Create(ProviderFailureKind.Unknown, "模型请求失败"),
        };
    }

    private static ProviderException Create(
        ProviderFailureKind kind,
        string userMessage,
        HttpStatusCode? statusCode = null) =>
        new(new ProviderFailure(kind, userMessage, statusCode is null ? null : (int)statusCode));

    private static bool IsConnectionRefused(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                return true;
            }
        }

        return false;
    }
}

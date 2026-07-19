using System.Diagnostics.CodeAnalysis;
using SelectionAssistant.Core.Prompting;

namespace SelectionAssistant.Core.Providers;

public enum ProviderFailureKind
{
    Unreachable,
    Authentication,
    ModelNotFound,
    RateLimited,
    Timeout,
    InvalidResponse,
    LocalServiceUnavailable,
    Cancelled,
    Unknown,
}

public sealed record ProviderRequest(
    string Model,
    IReadOnlyList<ConversationTurn> Messages,
    int? MaxOutputTokens = null);

public sealed record ProviderDelta(string Text);

public sealed record ConnectionTestResult(bool Success, ProviderFailure? Failure);

public sealed record ProviderFailure(
    ProviderFailureKind Kind,
    string UserMessage,
    int? StatusCode = null);

public interface IChatProvider
{
    ProviderKind Kind { get; }

    IAsyncEnumerable<ProviderDelta> StreamAsync(
        ProviderProfile profile,
        ProviderRequest request,
        CancellationToken cancellationToken);

    Task<ConnectionTestResult> TestConnectionAsync(
        ProviderProfile profile,
        CancellationToken cancellationToken);
}

public interface IProviderHub
{
    IAsyncEnumerable<ProviderDelta> StreamAsync(
        Guid profileId,
        ProviderRequest request,
        CancellationToken cancellationToken);

    Task<ConnectionTestResult> TestConnectionAsync(
        Guid profileId,
        CancellationToken cancellationToken);
}

[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "A provider exception must always carry a sanitized ProviderFailure.")]
public sealed class ProviderException : Exception
{
    public ProviderException(ProviderFailure failure, Exception? innerException = null)
        : base(failure.UserMessage, innerException)
    {
        Failure = failure;
    }

    public ProviderFailure Failure { get; }
}

public sealed class ProviderConfigurationException : Exception
{
    public ProviderConfigurationException()
        : base("模型配置无效")
    {
    }

    public ProviderConfigurationException(string message)
        : base(message)
    {
    }

    public ProviderConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

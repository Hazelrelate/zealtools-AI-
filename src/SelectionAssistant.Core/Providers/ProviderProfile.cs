namespace SelectionAssistant.Core.Providers;

public enum ProviderKind
{
    OpenAi,
    Gemini,
    DeepSeek,
    Ollama,
    OpenAiCompatible,
}

public sealed record ProviderProfile(
    Guid Id,
    string DisplayName,
    ProviderKind Kind,
    Uri BaseUri,
    string Model,
    string CredentialTarget,
    bool IsEnabled);

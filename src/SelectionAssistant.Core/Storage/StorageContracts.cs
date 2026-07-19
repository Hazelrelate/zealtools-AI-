using SelectionAssistant.Core.Settings;

namespace SelectionAssistant.Core.Storage;

public interface ISettingsStore
{
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}

public interface ICredentialVault
{
    Task WriteAsync(string target, string secret, CancellationToken cancellationToken = default);

    Task<string?> ReadAsync(string target, CancellationToken cancellationToken = default);

    Task DeleteAsync(string target, CancellationToken cancellationToken = default);

    Task DeleteAllAsync(CancellationToken cancellationToken = default);
}

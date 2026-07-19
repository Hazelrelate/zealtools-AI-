using CommunityToolkit.Mvvm.ComponentModel;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Providers;
using System.Collections.ObjectModel;

namespace SelectionAssistant.App.Settings;

public sealed record ProviderEditorInput(
    string DisplayName,
    ProviderKind Kind,
    string BaseUrl,
    string Model,
    string ApiKey,
    bool IsEnabled,
    Guid? ProfileId = null,
    bool ReplaceCredential = false);

public sealed record ProviderItemViewModel(
    Guid Id,
    string DisplayName,
    ProviderKind Kind,
    string BaseUrl,
    string Model,
    bool IsEnabled,
    bool IsDefault,
    string CredentialDisplay);

public sealed class ProviderSettingsViewModel : ObservableObject
{
    private const string CredentialMask = "••••••••";
    private readonly SettingsState _state;
    private readonly ICredentialVault _credentialVault;
    private readonly IProviderHub _providerHub;
    private readonly ISettingsConfirmationService _confirmationService;
    private readonly HashSet<Guid> _knownDeletedCredentials = [];
    private string? _errorMessage;
    private string? _connectionMessage;

    internal ProviderSettingsViewModel(
        SettingsState state,
        ICredentialVault credentialVault,
        IProviderHub providerHub,
        ISettingsConfirmationService confirmationService)
    {
        _state = state;
        _credentialVault = credentialVault;
        _providerHub = providerHub;
        _confirmationService = confirmationService;
        Items = [];
        RefreshItems();
    }

    public ObservableCollection<ProviderItemViewModel> Items { get; }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public string? ConnectionMessage
    {
        get => _connectionMessage;
        private set => SetProperty(ref _connectionMessage, value);
    }

    public async Task<bool> SaveAsync(
        ProviderEditorInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var previous = _state.Current;
        var existing = input.ProfileId is { } profileId
            ? previous.ProviderProfiles.FirstOrDefault(profile => profile.Id == profileId)
            : null;
        if (input.ProfileId is not null && existing is null)
        {
            ErrorMessage = "未找到模型配置";
            return false;
        }

        var id = existing?.Id ?? Guid.NewGuid();
        var credentialTarget = existing?.CredentialTarget ?? $"SelectionAssistant/Providers/{id:D}";
        if (!Uri.TryCreate(input.BaseUrl, UriKind.Absolute, out var baseUri))
        {
            ErrorMessage = "模型地址必须是有效的 HTTP 或 HTTPS 地址";
            return false;
        }

        var profile = new ProviderProfile(
            id,
            input.DisplayName.Trim(),
            input.Kind,
            baseUri,
            input.Model.Trim(),
            credentialTarget,
            input.IsEnabled);
        try
        {
            ProviderProfileValidator.Validate(profile);
        }
        catch (ProviderConfigurationException exception)
        {
            ErrorMessage = exception.Message;
            return false;
        }

        var profiles = previous.ProviderProfiles.ToList();
        if (existing is null)
        {
            profiles.Add(profile);
        }
        else
        {
            profiles[profiles.FindIndex(candidate => candidate.Id == id)] = profile;
        }

        var candidate = previous with { ProviderProfiles = profiles };
        try
        {
            await _state.SaveAsync(candidate, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            ErrorMessage = exception.Message;
            return false;
        }

        var shouldWriteCredential = existing is null
            ? !string.IsNullOrEmpty(input.ApiKey)
            : input.ReplaceCredential && !string.IsNullOrEmpty(input.ApiKey);
        if (shouldWriteCredential)
        {
            try
            {
                await _credentialVault.WriteAsync(
                    credentialTarget,
                    input.ApiKey,
                    cancellationToken);
                _knownDeletedCredentials.Remove(id);
            }
            catch (OperationCanceledException cancellationException)
                when (cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await _state.SaveAsync(previous, CancellationToken.None);
                }
                catch (Exception rollbackException)
                {
                    throw new InvalidOperationException(
                        "写入模型凭据已取消，且无法恢复原模型设置",
                        new AggregateException(cancellationException, rollbackException));
                }

                RefreshItems();
                throw;
            }
            catch (Exception credentialException)
            {
                try
                {
                    await _state.SaveAsync(previous, CancellationToken.None);
                }
                catch (Exception rollbackException)
                {
                    throw new InvalidOperationException(
                        "写入模型凭据失败，且无法恢复原模型设置",
                        new AggregateException(credentialException, rollbackException));
                }

                ErrorMessage = "模型凭据保存失败，已恢复原设置";
                RefreshItems();
                return false;
            }
        }

        ErrorMessage = null;
        RefreshItems();
        return true;
    }

    public async Task<bool> DeleteCredentialAsync(
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        var profile = _state.Current.ProviderProfiles.FirstOrDefault(candidate => candidate.Id == profileId);
        if (profile is null)
        {
            ErrorMessage = "未找到模型配置";
            return false;
        }

        await _credentialVault.DeleteAsync(profile.CredentialTarget, cancellationToken);
        _knownDeletedCredentials.Add(profileId);
        ErrorMessage = null;
        RefreshItems();
        return true;
    }

    public async Task<bool> DeleteAsync(
        Guid profileId,
        Guid? replacementDefaultId = null,
        bool acceptNoDefault = false,
        CancellationToken cancellationToken = default)
    {
        var previous = _state.Current;
        var profile = previous.ProviderProfiles.FirstOrDefault(candidate => candidate.Id == profileId);
        if (profile is null)
        {
            ErrorMessage = "未找到模型配置";
            return false;
        }

        var defaultId = previous.DefaultProviderId;
        if (defaultId == profileId)
        {
            if (replacementDefaultId is { } replacement &&
                replacement != profileId &&
                previous.ProviderProfiles.Any(candidate => candidate.Id == replacement))
            {
                defaultId = replacement;
            }
            else if (acceptNoDefault)
            {
                defaultId = null;
            }
            else
            {
                ErrorMessage = "删除默认模型前请选择另一个默认模型，或明确接受无默认模型";
                return false;
            }
        }

        var candidate = previous with
        {
            ProviderProfiles = previous.ProviderProfiles.Where(item => item.Id != profileId).ToArray(),
            DefaultProviderId = defaultId,
        };
        await _state.SaveAsync(candidate, cancellationToken);
        await _credentialVault.DeleteAsync(profile.CredentialTarget, cancellationToken);
        _knownDeletedCredentials.Remove(profileId);
        ErrorMessage = null;
        RefreshItems();
        return true;
    }

    public async Task<bool> SetDefaultAsync(
        Guid? profileId,
        CancellationToken cancellationToken = default)
    {
        if (profileId is not null &&
            !_state.Current.ProviderProfiles.Any(profile => profile.Id == profileId))
        {
            ErrorMessage = "未找到模型配置";
            return false;
        }

        await _state.SaveAsync(
            _state.Current with { DefaultProviderId = profileId },
            cancellationToken);
        ErrorMessage = null;
        RefreshItems();
        return true;
    }

    public async Task<bool> DeleteAllCredentialsAsync(
        CancellationToken cancellationToken = default)
    {
        if (!await _confirmationService.ConfirmAsync(
                SettingsConfirmationKind.DeleteAllCredentials,
                cancellationToken))
        {
            return false;
        }

        await _credentialVault.DeleteAllAsync(cancellationToken);
        foreach (var profile in _state.Current.ProviderProfiles)
        {
            _knownDeletedCredentials.Add(profile.Id);
        }
        RefreshItems();
        return true;
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        Guid profileId,
        CancellationToken cancellationToken = default)
    {
        var result = await _providerHub.TestConnectionAsync(profileId, cancellationToken);
        ConnectionMessage = result.Success ? "连接成功" : result.Failure?.UserMessage ?? "连接失败";
        return result;
    }

    private void RefreshItems()
    {
        Items.Clear();
        foreach (var profile in _state.Current.ProviderProfiles)
        {
            Items.Add(new ProviderItemViewModel(
                profile.Id,
                profile.DisplayName,
                profile.Kind,
                profile.BaseUri.AbsoluteUri,
                profile.Model,
                profile.IsEnabled,
                _state.Current.DefaultProviderId == profile.Id,
                _knownDeletedCredentials.Contains(profile.Id) ? string.Empty : CredentialMask));
        }
    }
}

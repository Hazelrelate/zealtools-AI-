using System.Runtime.CompilerServices;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Storage;

namespace SelectionAssistant.Infrastructure.Providers;

public sealed class ProviderHub : IProviderHub
{
    private readonly ISettingsStore _settingsStore;
    private readonly Dictionary<ProviderKind, IChatProvider> _providers;

    public ProviderHub(ISettingsStore settingsStore, IEnumerable<IChatProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(providers);
        _settingsStore = settingsStore;
        _providers = providers.ToDictionary(provider => provider.Kind);
    }

    public async IAsyncEnumerable<ProviderDelta> StreamAsync(
        Guid profileId,
        ProviderRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (profile, provider) = await ResolveAsync(profileId, cancellationToken)
            .ConfigureAwait(false);

        await foreach (var delta in provider.StreamAsync(
                           profile,
                           request,
                           cancellationToken))
        {
            yield return delta;
        }
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        Guid profileId,
        CancellationToken cancellationToken)
    {
        var (profile, provider) = await ResolveAsync(profileId, cancellationToken)
            .ConfigureAwait(false);
        return await provider.TestConnectionAsync(profile, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<(ProviderProfile Profile, IChatProvider Provider)> ResolveAsync(
        Guid profileId,
        CancellationToken cancellationToken)
    {
        var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        var profile = settings.ProviderProfiles.FirstOrDefault(candidate => candidate.Id == profileId);
        if (profile is null)
        {
            throw new ProviderConfigurationException("未找到模型配置");
        }

        if (!profile.IsEnabled)
        {
            throw new ProviderConfigurationException("模型配置已禁用");
        }

        if (!_providers.TryGetValue(profile.Kind, out var provider))
        {
            throw new ProviderConfigurationException("没有可用的模型适配器");
        }

        return (profile, provider);
    }
}

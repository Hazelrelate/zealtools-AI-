using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Core.Windows;

namespace SelectionAssistant.App.Settings;

public enum SettingsConfirmationKind
{
    DeleteAllCredentials,
    ClearHistory,
}

public interface ISettingsConfirmationService
{
    Task<bool> ConfirmAsync(
        SettingsConfirmationKind kind,
        CancellationToken cancellationToken = default);
}

public interface IHistorySessionOpener
{
    void Open(HistorySession session);
}

public interface ISettingsDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class TimeProviderSettingsDelay(TimeProvider timeProvider) : ISettingsDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, timeProvider, cancellationToken);
}

internal sealed class SettingsState(ISettingsStore store, AppSettings current)
{
    public AppSettings Current { get; private set; } = current;

    public async Task SaveAsync(
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        await store.SaveAsync(settings, cancellationToken);
        Current = settings;
    }
}

public sealed class SettingsViewModel : IDisposable
{
    private SettingsViewModel(
        GeneralSettingsViewModel general,
        ProviderSettingsViewModel providers,
        SkillSettingsViewModel skills,
        HistoryViewModel history)
    {
        General = general;
        Providers = providers;
        Skills = skills;
        History = history;
    }

    public GeneralSettingsViewModel General { get; }

    public ProviderSettingsViewModel Providers { get; }

    public SkillSettingsViewModel Skills { get; }

    public HistoryViewModel History { get; }

    public void Dispose() => History.Dispose();

    public static async Task<SettingsViewModel> LoadAsync(
        ISettingsStore settingsStore,
        ICredentialVault credentialVault,
        IProviderHub providerHub,
        SkillRegistry skillRegistry,
        IHistoryRepository historyRepository,
        ITriggerService triggerService,
        ISettingsConfirmationService confirmationService,
        IHistorySessionOpener historyOpener,
        ISettingsDelay delay,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(credentialVault);
        ArgumentNullException.ThrowIfNull(providerHub);
        ArgumentNullException.ThrowIfNull(skillRegistry);
        ArgumentNullException.ThrowIfNull(historyRepository);
        ArgumentNullException.ThrowIfNull(triggerService);
        ArgumentNullException.ThrowIfNull(confirmationService);
        ArgumentNullException.ThrowIfNull(historyOpener);
        ArgumentNullException.ThrowIfNull(delay);

        var settings = await settingsStore.LoadAsync(cancellationToken);
        HydrateSkillRegistry(skillRegistry, settings.Skills);
        var state = new SettingsState(settingsStore, settings);
        return new SettingsViewModel(
            new GeneralSettingsViewModel(state, triggerService),
            new ProviderSettingsViewModel(state, credentialVault, providerHub, confirmationService),
            new SkillSettingsViewModel(state, skillRegistry),
            new HistoryViewModel(historyRepository, confirmationService, historyOpener, delay));
    }

    private static void HydrateSkillRegistry(
        SkillRegistry registry,
        IReadOnlyList<SkillDefinition> persisted)
    {
        foreach (var existing in registry.All.Where(skill => skill.Origin == SkillOrigin.Custom).ToArray())
        {
            registry.Delete(existing.Id);
        }

        foreach (var skill in persisted)
        {
            if (registry.All.Any(existing => existing.Id == skill.Id))
            {
                registry.Update(skill);
            }
            else
            {
                registry.Add(skill);
            }
        }

        registry.Reorder(persisted.Select(skill => skill.Id).ToArray());
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SelectionAssistant.Core.Skills;
using System.Collections.ObjectModel;

namespace SelectionAssistant.App.Toolbar;

public sealed class ProviderSwitchRequestedEventArgs(string providerName) : EventArgs
{
    public string ProviderName { get; } = providerName;
}

public sealed partial class ToolbarViewModel : ObservableObject
{
    public ToolbarViewModel(
        SkillRegistry registry,
        IEnumerable<string>? sessionProviders = null,
        string? currentSessionProvider = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var enabled = registry.All
            .Where(skill => skill.IsEnabled)
            .OrderBy(skill => skill.Order)
            .ToArray();

        AllSkills = new ReadOnlyCollection<SkillDefinition>(enabled);
        PrimarySkills = new ObservableCollection<SkillDefinition>(enabled.Take(5));
        OverflowSkills = new ObservableCollection<SkillDefinition>(enabled.Skip(5));
        SessionProviders = new ReadOnlyCollection<string>(
            (sessionProviders ?? ["默认模型"])
                .Where(provider => !string.IsNullOrWhiteSpace(provider))
                .Distinct(StringComparer.Ordinal)
                .ToArray());
        CurrentSessionProvider = currentSessionProvider ??
            (SessionProviders.Count == 0 ? null : SessionProviders[0]);
    }

    public ObservableCollection<SkillDefinition> PrimarySkills { get; }

    public ObservableCollection<SkillDefinition> OverflowSkills { get; }

    public IReadOnlyList<SkillDefinition> AllSkills { get; }

    public IReadOnlyList<string> SessionProviders { get; }

    public string? CurrentSessionProvider { get; private set; }

    public event EventHandler<SkillDefinition>? SkillChosen;

    public event EventHandler? FreeQuestionChosen;

    public event EventHandler<ProviderSwitchRequestedEventArgs>? ProviderSwitchRequested;

    public event EventHandler? SkillManagementRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? MoreRequested;

    [RelayCommand]
    private void ChooseSkill(SkillDefinition? skill)
    {
        if (skill is null)
        {
            return;
        }

        if (skill.Id == BuiltInSkillIds.FreeQuestion)
        {
            FreeQuestionChosen?.Invoke(this, EventArgs.Empty);
            return;
        }

        SkillChosen?.Invoke(this, skill);
    }

    [RelayCommand]
    private void SwitchProvider(string? providerName)
    {
        if (string.IsNullOrWhiteSpace(providerName))
        {
            return;
        }

        CurrentSessionProvider = providerName;
        OnPropertyChanged(nameof(CurrentSessionProvider));
        ProviderSwitchRequested?.Invoke(this, new ProviderSwitchRequestedEventArgs(providerName));
    }

    [RelayCommand]
    private void RequestSkillManagement() =>
        SkillManagementRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void RequestSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void OpenMore() => MoreRequested?.Invoke(this, EventArgs.Empty);
}

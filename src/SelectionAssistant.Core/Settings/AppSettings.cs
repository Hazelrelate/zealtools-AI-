using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Skills;

namespace SelectionAssistant.Core.Settings;

public sealed record AppSettings(
    int SchemaVersion,
    bool Enabled,
    string HotKey,
    bool StartWithWindows,
    bool AutoPopupEnabled,
    IReadOnlyList<string> AutoPopupProcesses,
    string TranslationTarget,
    IReadOnlyList<SkillDefinition> Skills,
    IReadOnlyList<ProviderProfile> ProviderProfiles,
    Guid? DefaultProviderId)
{
    public static AppSettings CreateDefault() => new(
        1,
        true,
        "Ctrl+Alt+Q",
        false,
        true,
        [],
        "auto",
        BuiltInSkills.All,
        [],
        null);
}

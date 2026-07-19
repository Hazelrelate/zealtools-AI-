namespace SelectionAssistant.Core.Skills;

public enum SkillOrigin
{
    BuiltIn,
    Custom,
}

public sealed record SkillDefinition(
    Guid Id,
    string Name,
    string IconKey,
    string PromptTemplate,
    SkillOrigin Origin,
    bool IsEnabled,
    int Order)
{
    public static SkillDefinition Custom(string name, string iconKey, string prompt) =>
        new(Guid.NewGuid(), name.Trim(), iconKey, prompt, SkillOrigin.Custom, true, int.MaxValue);
}

public sealed class SkillValidationException(string message) : Exception(message);

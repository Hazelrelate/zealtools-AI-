using System.Text.RegularExpressions;
using SelectionAssistant.Core.Skills;

namespace SelectionAssistant.Core.Prompting;

public enum ChatRole
{
    System,
    User,
    Assistant,
}

public sealed record ConversationTurn(ChatRole Role, string Content);

public sealed record ComposedPrompt(
    string SelectionText,
    IReadOnlyList<ConversationTurn> Messages)
{
    public string UserText => Messages.Last(x => x.Role == ChatRole.User).Content;
}

public static class PromptComposer
{
    public static ComposedPrompt? ComposeInitial(
        SkillDefinition skill,
        string selection,
        string translationTarget)
    {
        if (skill.Id == BuiltInSkillIds.FreeQuestion)
        {
            return null;
        }

        var instruction = skill.PromptTemplate.Replace(
            "{selection}",
            selection,
            StringComparison.Ordinal);
        if (skill.Id == BuiltInSkillIds.Translate)
        {
            instruction = TranslationRule.Resolve(selection, translationTarget) + "\n\n" + instruction;
        }

        return new(selection, [new(ChatRole.User, instruction)]);
    }

    public static ComposedPrompt ComposeFollowUp(
        string selection,
        IReadOnlyList<ConversationTurn> priorTurns,
        string question) =>
        new(
            selection,
            [
                new(ChatRole.System, $"以下对话只围绕此选区：\n{selection}"),
                .. priorTurns,
                new(ChatRole.User, question.Trim()),
            ]);
}

internal static class TranslationRule
{
    private static readonly Regex ChineseCharacter = new(
        @"\p{IsCJKUnifiedIdeographs}",
        RegexOptions.CultureInvariant);

    public static string Resolve(string selection, string translationTarget)
    {
        if (!string.Equals(translationTarget, "auto", StringComparison.Ordinal))
        {
            return $"请将以下内容翻译为{translationTarget}。";
        }

        return ChineseCharacter.IsMatch(selection)
            ? "请将以下内容翻译为英文。"
            : "请将以下内容翻译为简体中文。";
    }
}

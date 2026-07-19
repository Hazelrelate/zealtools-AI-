namespace SelectionAssistant.Core.Skills;

public static class BuiltInSkillIds
{
    public static readonly Guid Explain = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid Translate = Guid.Parse("22222222-2222-4222-8222-222222222222");
    public static readonly Guid Summarize = Guid.Parse("33333333-3333-4333-8333-333333333333");
    public static readonly Guid Polish = Guid.Parse("44444444-4444-4444-8444-444444444444");
    public static readonly Guid Expand = Guid.Parse("55555555-5555-4555-8555-555555555555");
    public static readonly Guid Rebut = Guid.Parse("66666666-6666-4666-8666-666666666666");
    public static readonly Guid FreeQuestion = Guid.Parse("77777777-7777-4777-8777-777777777777");
}

public static class IconCatalog
{
    public static IReadOnlySet<string> Keys { get; } = new HashSet<string>(
        ["Explain", "Translate", "Summarize", "Polish", "Expand", "Rebut", "Question", "Edit", "Search"],
        StringComparer.Ordinal);
}

public static class BuiltInSkills
{
    public static IReadOnlyList<SkillDefinition> All { get; } = Array.AsReadOnly<SkillDefinition>(
    [
        new(
            BuiltInSkillIds.Explain,
            "解释",
            "Explain",
            "请用简体中文清晰解释以下内容，说明核心含义和必要背景：\n\n{selection}",
            SkillOrigin.BuiltIn,
            true,
            0),
        new(
            BuiltInSkillIds.Translate,
            "翻译",
            "Translate",
            "请按目标语言准确、自然地翻译以下内容，只输出译文：\n\n{selection}",
            SkillOrigin.BuiltIn,
            true,
            1),
        new(
            BuiltInSkillIds.Summarize,
            "总结",
            "Summarize",
            "请用简体中文概括以下内容的核心观点和关键事实：\n\n{selection}",
            SkillOrigin.BuiltIn,
            true,
            2),
        new(
            BuiltInSkillIds.Polish,
            "润色",
            "Polish",
            "请保持原文语言、事实与语气，提升表达的准确性、流畅性和结构：\n\n{selection}",
            SkillOrigin.BuiltIn,
            true,
            3),
        new(
            BuiltInSkillIds.Expand,
            "扩写",
            "Expand",
            "请保持原文语言和核心观点，补充必要细节并增强逻辑衔接：\n\n{selection}",
            SkillOrigin.BuiltIn,
            true,
            4),
        new(
            BuiltInSkillIds.Rebut,
            "反驳",
            "Rebut",
            "请用简体中文分析以下内容的薄弱前提、证据缺口和可能反例：\n\n{selection}",
            SkillOrigin.BuiltIn,
            true,
            5),
        new(
            BuiltInSkillIds.FreeQuestion,
            "自由提问",
            "Question",
            "{selection}",
            SkillOrigin.BuiltIn,
            true,
            6),
    ]);
}

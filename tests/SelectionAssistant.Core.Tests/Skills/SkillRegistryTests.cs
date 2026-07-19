using SelectionAssistant.Core.Skills;

namespace SelectionAssistant.Core.Tests.Skills;

[TestClass]
public sealed class SkillRegistryTests
{
    private static readonly string[] DefaultNames =
        ["解释", "翻译", "总结", "润色", "扩写", "反驳", "自由提问"];

    private static readonly string[] DefaultToolbarNames =
        ["解释", "翻译", "总结", "润色", "扩写"];

    private static readonly string[] ReorderedToolbarNames =
        ["反驳", "自由提问", "解释", "翻译", "总结"];

    private static readonly string[] ToolbarNamesAfterExplainDisabled =
        ["翻译", "总结", "润色", "扩写", "反驳"];

    [TestMethod]
    public void Defaults_HaveSevenSkills_AndToolbarUsesFirstFiveEnabled()
    {
        var registry = SkillRegistry.CreateDefault();

        CollectionAssert.AreEqual(
            DefaultNames,
            registry.All.Select(x => x.Name).ToArray());
        CollectionAssert.AreEqual(
            DefaultToolbarNames,
            registry.ToolbarSkills.Select(x => x.Name).ToArray());
    }

    [TestMethod]
    public void BuiltInIds_AreStable()
    {
        Assert.AreEqual(Guid.Parse("11111111-1111-4111-8111-111111111111"), BuiltInSkillIds.Explain);
        Assert.AreEqual(Guid.Parse("22222222-2222-4222-8222-222222222222"), BuiltInSkillIds.Translate);
        Assert.AreEqual(Guid.Parse("33333333-3333-4333-8333-333333333333"), BuiltInSkillIds.Summarize);
        Assert.AreEqual(Guid.Parse("44444444-4444-4444-8444-444444444444"), BuiltInSkillIds.Polish);
        Assert.AreEqual(Guid.Parse("55555555-5555-4555-8555-555555555555"), BuiltInSkillIds.Expand);
        Assert.AreEqual(Guid.Parse("66666666-6666-4666-8666-666666666666"), BuiltInSkillIds.Rebut);
        Assert.AreEqual(Guid.Parse("77777777-7777-4777-8777-777777777777"), BuiltInSkillIds.FreeQuestion);
    }

    [TestMethod]
    public void CustomSkill_RejectsMissingSelectionToken()
    {
        var skill = SkillDefinition.Custom("改写", "Edit", "请改写正文");

        var error = Assert.ThrowsExactly<SkillValidationException>(
            () => SkillRegistry.CreateDefault().Add(skill));

        Assert.AreEqual("提示词必须包含 {selection}", error.Message);
    }

    [TestMethod]
    public void CustomSkill_SelectionTokenIsCaseSensitive()
    {
        var skill = SkillDefinition.Custom("改写", "Edit", "请改写 {Selection}");

        var error = Assert.ThrowsExactly<SkillValidationException>(
            () => SkillRegistry.CreateDefault().Add(skill));

        Assert.AreEqual("提示词必须包含 {selection}", error.Message);
    }

    [TestMethod]
    public void Reorder_ChangesFirstFiveToolbarSkills()
    {
        var registry = SkillRegistry.CreateDefault();
        var reorderedIds = new[]
        {
            BuiltInSkillIds.Rebut,
            BuiltInSkillIds.FreeQuestion,
            BuiltInSkillIds.Explain,
            BuiltInSkillIds.Translate,
            BuiltInSkillIds.Summarize,
            BuiltInSkillIds.Polish,
            BuiltInSkillIds.Expand,
        };

        registry.Reorder(reorderedIds);

        CollectionAssert.AreEqual(
            ReorderedToolbarNames,
            registry.ToolbarSkills.Select(x => x.Name).ToArray());
    }

    [TestMethod]
    public void DisabledSkill_IsHiddenAndNextEnabledSkillFillsToolbar()
    {
        var registry = SkillRegistry.CreateDefault();
        var explain = registry.All.Single(x => x.Id == BuiltInSkillIds.Explain);

        registry.Update(explain with { IsEnabled = false });

        CollectionAssert.AreEqual(
            ToolbarNamesAfterExplainDisabled,
            registry.ToolbarSkills.Select(x => x.Name).ToArray());
    }

    [TestMethod]
    public void BuiltInSkill_CannotBeDeleted_ButCanBeRestored()
    {
        var registry = SkillRegistry.CreateDefault();
        var explain = registry.All.Single(x => x.Id == BuiltInSkillIds.Explain);
        registry.Update(explain with
        {
            Name = "已修改",
            IsEnabled = false,
            PromptTemplate = "修改后的提示 {selection}",
        });

        var error = Assert.ThrowsExactly<SkillValidationException>(
            () => registry.Delete(BuiltInSkillIds.Explain));
        registry.RestoreBuiltIn(BuiltInSkillIds.Explain);

        Assert.AreEqual("内置技能不能删除", error.Message);
        Assert.AreEqual(
            BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Explain),
            registry.All.Single(x => x.Id == BuiltInSkillIds.Explain));
    }

    [TestMethod]
    public void RestoreBuiltIn_RestoresDefaultsButPreservesCurrentOrder()
    {
        var registry = SkillRegistry.CreateDefault();
        registry.Reorder(
        [
            BuiltInSkillIds.Translate,
            BuiltInSkillIds.Summarize,
            BuiltInSkillIds.Polish,
            BuiltInSkillIds.Expand,
            BuiltInSkillIds.Rebut,
            BuiltInSkillIds.FreeQuestion,
            BuiltInSkillIds.Explain,
        ]);
        var reordered = registry.All.Single(x => x.Id == BuiltInSkillIds.Explain);
        registry.Update(reordered with
        {
            Name = "已修改",
            IconKey = "Edit",
            PromptTemplate = "修改后的提示 {selection}",
            IsEnabled = false,
        });

        registry.RestoreBuiltIn(BuiltInSkillIds.Explain);

        var defaultSkill = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Explain);
        var restored = registry.All.Single(x => x.Id == BuiltInSkillIds.Explain);
        Assert.AreEqual(6, restored.Order);
        Assert.AreEqual(defaultSkill with { Order = 6 }, restored);
        CollectionAssert.AreEqual(
            ToolbarNamesAfterExplainDisabled,
            registry.ToolbarSkills.Select(x => x.Name).ToArray());
    }

    [TestMethod]
    public void CustomSkill_CanBeDeleted()
    {
        var registry = SkillRegistry.CreateDefault();
        var skill = SkillDefinition.Custom("改写", "Edit", "请改写 {selection}");
        registry.Add(skill);

        registry.Delete(skill.Id);

        Assert.IsFalse(registry.All.Any(x => x.Id == skill.Id));
    }

    [TestMethod]
    public void Name_AcceptsOneToTwentyCharacters()
    {
        var registry = SkillRegistry.CreateDefault();
        var oneCharacter = SkillDefinition.Custom("改", "Edit", "处理 {selection}");
        var twentyCharacters = SkillDefinition.Custom(new string('名', 20), "Edit", "处理 {selection}");

        registry.Add(oneCharacter);
        registry.Add(twentyCharacters);

        Assert.IsTrue(registry.All.Contains(oneCharacter));
        Assert.IsTrue(registry.All.Contains(twentyCharacters));
    }

    [TestMethod]
    public void Name_RejectsEmptyOrMoreThanTwentyCharacters()
    {
        var registry = SkillRegistry.CreateDefault();
        var emptyName = SkillDefinition.Custom(" ", "Edit", "处理 {selection}");
        var longName = SkillDefinition.Custom(new string('名', 21), "Edit", "处理 {selection}");

        Assert.ThrowsExactly<SkillValidationException>(() => registry.Add(emptyName));
        Assert.ThrowsExactly<SkillValidationException>(() => registry.Add(longName));
    }

    [TestMethod]
    public void Prompt_AcceptsUpToTenThousandCharacters()
    {
        var prompt = "{selection}" + new string('字', 10_000 - "{selection}".Length);
        var skill = SkillDefinition.Custom("改写", "Edit", prompt);
        var registry = SkillRegistry.CreateDefault();

        registry.Add(skill);

        Assert.IsTrue(registry.All.Contains(skill));
    }

    [TestMethod]
    public void Prompt_RejectsEmptyOrMoreThanTenThousandCharacters()
    {
        var registry = SkillRegistry.CreateDefault();
        var emptyPrompt = SkillDefinition.Custom("改写", "Edit", string.Empty);
        var longPrompt = SkillDefinition.Custom(
            "改写",
            "Edit",
            "{selection}" + new string('字', 10_001 - "{selection}".Length));

        Assert.ThrowsExactly<SkillValidationException>(() => registry.Add(emptyPrompt));
        Assert.ThrowsExactly<SkillValidationException>(() => registry.Add(longPrompt));
    }

    [TestMethod]
    public void Icon_RejectsUnknownCatalogKey()
    {
        var skill = SkillDefinition.Custom("改写", "Unknown", "处理 {selection}");

        Assert.ThrowsExactly<SkillValidationException>(
            () => SkillRegistry.CreateDefault().Add(skill));
    }
}

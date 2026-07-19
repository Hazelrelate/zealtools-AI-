using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Skills;

namespace SelectionAssistant.Core.Tests.Prompting;

[TestClass]
public sealed class PromptComposerTests
{
    [TestMethod]
    public void Translation_ChineseSelectionTargetsEnglish()
    {
        var skill = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Translate);

        var request = PromptComposer.ComposeInitial(skill, "这是一段中文。", "auto");

        Assert.IsNotNull(request);
        StringAssert.Contains(request.UserText, "翻译为英文");
        StringAssert.Contains(request.UserText, "这是一段中文。");
    }

    [TestMethod]
    public void Translation_NonChineseSelectionTargetsSimplifiedChinese()
    {
        var skill = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Translate);

        var request = PromptComposer.ComposeInitial(skill, "An English sentence.", "auto");

        Assert.IsNotNull(request);
        StringAssert.Contains(request.UserText, "翻译为简体中文");
    }

    [TestMethod]
    public void Translation_ExplicitTargetOverridesAutomaticDetection()
    {
        var skill = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Translate);

        var request = PromptComposer.ComposeInitial(skill, "这是一段中文。", "日文");

        Assert.IsNotNull(request);
        StringAssert.Contains(request.UserText, "请将以下内容翻译为日文。");
    }

    [TestMethod]
    public void FreeQuestion_DoesNotCreateRequestBeforeQuestionExists()
    {
        var skill = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.FreeQuestion);

        Assert.IsNull(PromptComposer.ComposeInitial(skill, "选区", "auto"));
    }

    [TestMethod]
    public void FollowUp_ContainsOnlyCurrentSelectionAndCurrentSessionTurns()
    {
        var turns = new[] { new ConversationTurn(ChatRole.Assistant, "第一答") };

        var request = PromptComposer.ComposeFollowUp("原选区", turns, "为什么？");

        Assert.HasCount(3, request.Messages);
        Assert.AreEqual("原选区", request.SelectionText);
        Assert.AreEqual(ChatRole.System, request.Messages[0].Role);
        Assert.AreEqual(turns[0], request.Messages[1]);
        Assert.AreEqual("为什么？", request.Messages[^1].Content);
    }

    [TestMethod]
    public void FollowUp_TrimsCurrentQuestion()
    {
        var request = PromptComposer.ComposeFollowUp("选区", [], "  为什么？  ");

        Assert.AreEqual("为什么？", request.Messages[^1].Content);
    }

    [TestMethod]
    public void PolishAndExpand_ExplicitlyKeepOriginalLanguage()
    {
        var polish = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Polish);
        var expand = BuiltInSkills.All.Single(x => x.Id == BuiltInSkillIds.Expand);

        var polishRequest = PromptComposer.ComposeInitial(polish, "Original.", "auto");
        var expandRequest = PromptComposer.ComposeInitial(expand, "Original.", "auto");

        Assert.IsNotNull(polishRequest);
        Assert.IsNotNull(expandRequest);
        StringAssert.Contains(polishRequest.UserText, "保持原文语言");
        StringAssert.Contains(expandRequest.UserText, "保持原文语言");
    }
}

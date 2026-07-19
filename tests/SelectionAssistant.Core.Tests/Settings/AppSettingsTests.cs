using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Settings;

namespace SelectionAssistant.Core.Tests.Settings;

[TestClass]
public sealed class AppSettingsTests
{
    [TestMethod]
    public void CreateDefault_ReturnsSpecifiedDefaults()
    {
        var settings = AppSettings.CreateDefault();

        Assert.AreEqual(1, settings.SchemaVersion);
        Assert.IsTrue(settings.Enabled);
        Assert.AreEqual("Ctrl+Alt+Q", settings.HotKey);
        Assert.IsFalse(settings.StartWithWindows);
        Assert.IsTrue(settings.AutoPopupEnabled);
        Assert.IsEmpty(settings.AutoPopupProcesses);
        Assert.AreEqual("auto", settings.TranslationTarget);
        Assert.HasCount(7, settings.Skills);
        Assert.IsEmpty(settings.ProviderProfiles);
        Assert.IsNull(settings.DefaultProviderId);
    }

    [TestMethod]
    public void SelectionContext_OneHundredThousandAndOneCharactersIsOversized()
    {
        var context = new SelectionContext(
            new string('字', SelectionContext.MaxCharacters + 1),
            new NativeWindowHandle(0),
            "source",
            1,
            2,
            new ScreenPoint(0, 0),
            DateTimeOffset.UtcNow);

        Assert.IsTrue(context.IsOversized);
    }

    [TestMethod]
    public void SelectionContext_WhitespaceIsEmpty_AndMaximumLengthIsNotOversized()
    {
        var context = new SelectionContext(
            new string('字', SelectionContext.MaxCharacters),
            new NativeWindowHandle(0),
            "source",
            1,
            2,
            new ScreenPoint(0, 0),
            DateTimeOffset.UtcNow);
        var empty = context with { Text = "  \r\n" };

        Assert.IsFalse(context.IsOversized);
        Assert.IsTrue(empty.IsEmpty);
    }
}

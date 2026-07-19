using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;

namespace SelectionAssistant.Core.Tests.Windows;

[TestClass]
public sealed class WindowPlacementTests
{
    [TestMethod]
    [DataRow(1900, 1060, 300, 56, 0, 0, 1920, 1080, 1588, 992)]
    [DataRow(-10, 10, 300, 56, -1920, 0, 1920, 1080, -322, 22)]
    [DataRow(500, 500, 300, 56, 0, 0, 1920, 1040, 512, 512)]
    public void PlaceToolbar_FlipsThenClampsToMonitorWorkArea(
        int mouseX,
        int mouseY,
        int width,
        int height,
        int workX,
        int workY,
        int workWidth,
        int workHeight,
        int expectedX,
        int expectedY)
    {
        var actual = WindowPlacement.PlaceToolbar(
            new ScreenPoint(mouseX, mouseY),
            new ScreenSize(width, height),
            new ScreenRect(workX, workY, workWidth, workHeight),
            gap: 12);

        Assert.AreEqual(new ScreenPoint(expectedX, expectedY), actual);
    }

    [TestMethod]
    public void PlaceToolbar_WhenToolbarExceedsWorkArea_AnchorsAtWorkAreaOrigin()
    {
        var actual = WindowPlacement.PlaceToolbar(
            new ScreenPoint(-1900, 20),
            new ScreenSize(500, 200),
            new ScreenRect(-1920, 0, 320, 120),
            gap: 12);

        Assert.AreEqual(new ScreenPoint(-1920, 0), actual);
    }

    [TestMethod]
    [DataRow(96, 300.0, 300)]
    [DataRow(120, 300.0, 375)]
    [DataRow(144, 300.0, 450)]
    public void DipToPhysical_UsesMonitorDpiWithoutCrossingPixelBoundary(
        int dpi,
        double dip,
        int expectedPhysical)
    {
        Assert.AreEqual(expectedPhysical, WindowPlacement.DipToPhysical(dip, dpi));
        Assert.AreEqual(dip, WindowPlacement.PhysicalToDip(expectedPhysical, dpi), 0.001);
    }

    [TestMethod]
    public void DipToPhysical_RoundsOutwardForFractionalToolbarBounds()
    {
        Assert.AreEqual(126, WindowPlacement.DipToPhysical(100.1, 120));
    }

    [TestMethod]
    [DataRow(96, 1588, 992)]
    [DataRow(120, 1513, 978)]
    [DataRow(144, 1438, 964)]
    public void DpiScaledToolbar_FlipsInsidePhysicalWorkArea(
        int dpi,
        int expectedX,
        int expectedY)
    {
        var size = new ScreenSize(
            WindowPlacement.DipToPhysical(300, dpi),
            WindowPlacement.DipToPhysical(56, dpi));
        var workArea = new ScreenRect(0, 0, 1920, 1080);

        var actual = WindowPlacement.PlaceToolbar(
            new ScreenPoint(1900, 1060),
            size,
            workArea,
            gap: 12);

        Assert.AreEqual(new ScreenPoint(expectedX, expectedY), actual);
        Assert.IsGreaterThanOrEqualTo(workArea.X, actual.X);
        Assert.IsLessThanOrEqualTo(workArea.Right, actual.X + size.Width);
        Assert.IsGreaterThanOrEqualTo(workArea.Y, actual.Y);
        Assert.IsLessThanOrEqualTo(workArea.Bottom, actual.Y + size.Height);
    }
}

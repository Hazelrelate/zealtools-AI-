using SelectionAssistant.Core.Selection;

namespace SelectionAssistant.Core.Windows;

public readonly record struct ScreenSize(int Width, int Height);

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;
}

public static class WindowPlacement
{
    private const int DefaultDpi = 96;

    public static ScreenPoint PlaceToolbar(
        ScreenPoint mousePosition,
        ScreenSize toolbarSize,
        ScreenRect workArea,
        int gap)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(toolbarSize.Width);
        ArgumentOutOfRangeException.ThrowIfNegative(toolbarSize.Height);
        ArgumentOutOfRangeException.ThrowIfNegative(workArea.Width);
        ArgumentOutOfRangeException.ThrowIfNegative(workArea.Height);
        ArgumentOutOfRangeException.ThrowIfNegative(gap);

        var rightCandidate = (long)mousePosition.X + gap;
        var leftCandidate = (long)mousePosition.X - gap - toolbarSize.Width;
        var belowCandidate = (long)mousePosition.Y + gap;
        var aboveCandidate = (long)mousePosition.Y - gap - toolbarSize.Height;

        var x = rightCandidate + toolbarSize.Width <= workArea.Right
            ? rightCandidate
            : leftCandidate;
        var y = belowCandidate + toolbarSize.Height <= workArea.Bottom
            ? belowCandidate
            : aboveCandidate;

        return new ScreenPoint(
            ClampAxis(x, toolbarSize.Width, workArea.X, workArea.Width),
            ClampAxis(y, toolbarSize.Height, workArea.Y, workArea.Height));
    }

    public static int DipToPhysical(double dip, int dpi)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(dip);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(dpi, 0);
        return checked((int)Math.Ceiling(dip * dpi / DefaultDpi));
    }

    public static double PhysicalToDip(int physicalPixels, int dpi)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(dpi, 0);
        return physicalPixels * (double)DefaultDpi / dpi;
    }

    private static int ClampAxis(long candidate, int windowLength, int workStart, int workLength)
    {
        if (windowLength >= workLength)
        {
            return workStart;
        }

        var maximum = (long)workStart + workLength - windowLength;
        return checked((int)Math.Clamp(candidate, workStart, maximum));
    }
}

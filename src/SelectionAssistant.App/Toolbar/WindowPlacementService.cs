using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Windows;
using System.Runtime.InteropServices;
using System.Windows;

namespace SelectionAssistant.App.Toolbar;

public readonly record struct ToolbarPlacement(
    ScreenPoint PhysicalPosition,
    ScreenSize PhysicalSize,
    double DipLeft,
    double DipTop,
    int DpiX,
    int DpiY);

public sealed class WindowPlacementService
{
    private const uint MonitorDefaultToNearest = 2;
    private const int DefaultDpi = 96;

    public static ToolbarPlacement PlaceToolbar(
        ScreenPoint mousePosition,
        System.Windows.Size toolbarSizeInDip,
        int gap = 6)
    {
        var nativePoint = new NativePoint(mousePosition.X, mousePosition.Y);
        var monitor = MonitorFromPoint(nativePoint, MonitorDefaultToNearest);
        if (monitor == 0)
        {
            throw new InvalidOperationException("无法确定光标所在显示器。");
        }

        var monitorInfo = new MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<MonitorInfo>(),
        };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            throw new InvalidOperationException("无法读取显示器工作区。");
        }

        var dpiX = DefaultDpi;
        var dpiY = DefaultDpi;
        if (GetDpiForMonitor(monitor, MonitorDpiType.Effective, out var nativeDpiX, out var nativeDpiY) == 0)
        {
            dpiX = checked((int)nativeDpiX);
            dpiY = checked((int)nativeDpiY);
        }

        var toolbarSize = new ScreenSize(
            WindowPlacement.DipToPhysical(toolbarSizeInDip.Width, dpiX),
            WindowPlacement.DipToPhysical(toolbarSizeInDip.Height, dpiY));
        var workArea = new ScreenRect(
            monitorInfo.WorkArea.Left,
            monitorInfo.WorkArea.Top,
            monitorInfo.WorkArea.Right - monitorInfo.WorkArea.Left,
            monitorInfo.WorkArea.Bottom - monitorInfo.WorkArea.Top);
        var physicalPosition = WindowPlacement.PlaceToolbar(
            mousePosition,
            toolbarSize,
            workArea,
            gap);

        return new ToolbarPlacement(
            physicalPosition,
            toolbarSize,
            WindowPlacement.PhysicalToDip(physicalPosition.X, dpiX),
            WindowPlacement.PhysicalToDip(physicalPosition.Y, dpiY),
            dpiX,
            dpiY);
    }

    private enum MonitorDpiType
    {
        Effective = 0,
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint Size;
        public NativeRect Monitor;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo monitorInfo);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(
        nint monitor,
        MonitorDpiType dpiType,
        out uint dpiX,
        out uint dpiY);
}

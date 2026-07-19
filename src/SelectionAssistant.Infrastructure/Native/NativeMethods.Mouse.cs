using System.Runtime.InteropServices;

namespace SelectionAssistant.Infrastructure.Native;

internal static partial class NativeMethods
{
    internal const int WhMouseLowLevel = 14;
    internal const nuint WmMouseMove = 0x0200;
    internal const nuint WmLeftButtonDown = 0x0201;
    internal const nuint WmLeftButtonUp = 0x0202;

    [LibraryImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    internal static partial nint SetWindowsHookEx(
        int hookId,
        nint callback,
        nint module,
        uint threadId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    internal static partial nint CallNextHookEx(
        nint hook,
        int code,
        nuint message,
        nint data);
}

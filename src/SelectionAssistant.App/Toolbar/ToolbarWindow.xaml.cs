using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Skills;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WpfContextMenu = System.Windows.Controls.ContextMenu;
using WpfMenuItem = System.Windows.Controls.MenuItem;
using WpfSeparator = System.Windows.Controls.Separator;

namespace SelectionAssistant.App.Toolbar;

public partial class ToolbarWindow : Window
{
    private const int ExtendedStyleIndex = -20;
    private const long ToolWindowStyle = 0x00000080L;
    private const long NoActivateStyle = 0x08000000L;
    private const int MouseActivateMessage = 0x0021;
    private const int HotKeyMessage = 0x0312;
    private const int NoActivateResult = 3;
    private const int EscapeHotKeyId = 0x5341;
    private const uint VirtualKeyEscape = 0x1B;
    private const int LowLevelMouseHook = 14;
    private const int LeftButtonDownMessage = 0x0201;
    private const int RightButtonDownMessage = 0x0204;
    private const int MiddleButtonDownMessage = 0x0207;
    private const int VirtualKeyLeftButton = 0x01;
    private const int VirtualKeyRightButton = 0x02;
    private const int VirtualKeyMiddleButton = 0x04;
    private const long OutsideDismissalSuppressionMilliseconds = 750;
    private const uint NoActivateFlag = 0x0010;
    private const nint TopmostHandle = -1;

    private static WeakReference<ToolbarWindow>? s_activeToolbar;
    private static long s_automaticPopupSuppressedUntil;

    private readonly bool _installLowLevelMouseHook;
    private readonly NativeMouseHookProcedure _mouseHookProcedure;
    private readonly DispatcherTimer _hoverTimer;
    private readonly DispatcherTimer _outsideClickFallbackTimer;
    private HwndSource? _source;
    private nint _windowHandle;
    private nint _mouseHook;
    private ToolbarPlacement? _placement;
    private WpfContextMenu? _actionMenu;
    private bool _activationAllowed;
    private bool _closing;
    private bool _menuOpen;
    private bool _pointerButtonWasDown;

    public ToolbarWindow(
        ToolbarViewModel viewModel)
        : this(viewModel, installLowLevelMouseHook: true)
    {
    }

    internal ToolbarWindow(
        ToolbarViewModel viewModel,
        bool installLowLevelMouseHook)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        ViewModel = viewModel;
        _installLowLevelMouseHook = installLowLevelMouseHook;
        _mouseHookProcedure = OnLowLevelMouse;
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(80),
        };
        _hoverTimer.Tick += OnHoverTimerTick;
        _outsideClickFallbackTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(20),
        };
        _outsideClickFallbackTimer.Tick += OnOutsideClickFallbackTimerTick;

        InitializeComponent();
        DataContext = viewModel;
    }

    public ToolbarViewModel ViewModel { get; }

    internal event EventHandler? ActionMenuOpened;

    internal static bool IsAutomaticPopupSuppressed =>
        Environment.TickCount64 < Volatile.Read(ref s_automaticPopupSuppressedUntil);

    public void ShowAt(ScreenPoint mousePosition)
    {
        CloseActiveToolbar();
        s_activeToolbar = new WeakReference<ToolbarWindow>(this);

        _placement = WindowPlacementService.PlaceToolbar(
            mousePosition,
            new System.Windows.Size(Width, Height));
        Opacity = 0;
        Show();
    }

    public void CloseToolbar()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(CloseToolbar);
            return;
        }

        if (_closing)
        {
            return;
        }

        _closing = true;
        CloseActionMenu();
        Close();
    }

    public static void CloseActiveToolbar()
    {
        if (s_activeToolbar is not null &&
            s_activeToolbar.TryGetTarget(out var toolbar) &&
            !toolbar._closing)
        {
            toolbar.CloseToolbar();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _windowHandle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_windowHandle);
        _source?.AddHook(WindowMessageHook);

        var extendedStyle = GetWindowLongPtr(_windowHandle, ExtendedStyleIndex).ToInt64();
        _ = SetWindowLongPtr(
            _windowHandle,
            ExtendedStyleIndex,
            new nint(extendedStyle | ToolWindowStyle | NoActivateStyle));

        _ = RegisterHotKey(_windowHandle, EscapeHotKeyId, 0, VirtualKeyEscape);
        InputManager.Current.PreProcessInput += OnPreProcessInput;
        if (_installLowLevelMouseHook)
        {
            InstallMouseHook();
        }

        _pointerButtonWasDown = IsAnyPointerButtonDown();
        _outsideClickFallbackTimer.Start();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        ApplyPhysicalPlacement();
        Opacity = 1;
    }

    protected override void OnClosed(EventArgs e)
    {
        _hoverTimer.Stop();
        _hoverTimer.Tick -= OnHoverTimerTick;
        _outsideClickFallbackTimer.Stop();
        _outsideClickFallbackTimer.Tick -= OnOutsideClickFallbackTimerTick;
        InputManager.Current.PreProcessInput -= OnPreProcessInput;

        if (_windowHandle != 0)
        {
            _ = UnregisterHotKey(_windowHandle, EscapeHotKeyId);
        }

        if (_mouseHook != 0)
        {
            _ = UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }

        _source?.RemoveHook(WindowMessageHook);
        _source = null;
        CloseActionMenu();

        if (s_activeToolbar is not null &&
            s_activeToolbar.TryGetTarget(out var active) &&
            ReferenceEquals(active, this))
        {
            s_activeToolbar = null;
        }

        base.OnClosed(e);
    }

    private void OnIndicatorMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_menuOpen || _closing)
        {
            return;
        }

        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    private void OnIndicatorMouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
        _hoverTimer.Stop();

    private void OnIndicatorClick(object sender, RoutedEventArgs e)
    {
        _hoverTimer.Stop();
        OpenActionMenu();
    }

    private void OnHoverTimerTick(object? sender, EventArgs e)
    {
        _hoverTimer.Stop();
        if (IndicatorButton.IsMouseOver)
        {
            OpenActionMenu();
        }
    }

    private void OpenActionMenu()
    {
        if (_menuOpen || _closing)
        {
            return;
        }

        AllowActivationForFollowUp();
        _actionMenu = BuildActionMenu();
        _actionMenu.StaysOpen = false;
        _menuOpen = true;
        _actionMenu.Closed += OnActionMenuClosed;
        IndicatorButton.ContextMenu = _actionMenu;
        _actionMenu.PlacementTarget = IndicatorButton;
        _actionMenu.Placement = PlacementMode.Right;
        _actionMenu.HorizontalOffset = 8;
        _actionMenu.IsOpen = true;
        ActionMenuOpened?.Invoke(this, EventArgs.Empty);
    }

    private WpfContextMenu BuildActionMenu()
    {
        var menu = new WpfContextMenu
        {
            Style = (Style)FindResource("ToolbarContextMenuStyle"),
        };

        foreach (var skill in ViewModel.AllSkills)
        {
            var item = CreateSkillMenuItem(skill);
            item.Click += (_, _) =>
            {
                ViewModel.ChooseSkillCommand.Execute(skill);
                CloseToolbar();
            };
            _ = menu.Items.Add(item);
        }

        _ = menu.Items.Add(new WpfSeparator
        {
            Style = (Style)FindResource("ToolbarSeparatorStyle"),
        });

        var providerMenu = CreateMenuItem("会话模型", "SessionProviderMenu");
        foreach (var provider in ViewModel.SessionProviders)
        {
            var providerItem = CreateMenuItem(provider, $"SessionProvider.{provider}");
            providerItem.IsCheckable = true;
            providerItem.IsChecked = string.Equals(
                provider,
                ViewModel.CurrentSessionProvider,
                StringComparison.Ordinal);
            providerItem.Click += (_, _) =>
            {
                ViewModel.SwitchProviderCommand.Execute(provider);
                CloseToolbar();
            };
            _ = providerMenu.Items.Add(providerItem);
        }

        _ = menu.Items.Add(providerMenu);

        var skillsItem = CreateMenuItem("技能管理", "SkillManagementMenuItem");
        skillsItem.Click += (_, _) =>
        {
            ViewModel.RequestSkillManagementCommand.Execute(null);
            CloseToolbar();
        };
        _ = menu.Items.Add(skillsItem);

        var settingsItem = CreateMenuItem("设置", "SettingsMenuItem");
        settingsItem.Click += (_, _) =>
        {
            ViewModel.RequestSettingsCommand.Execute(null);
            CloseToolbar();
        };
        _ = menu.Items.Add(settingsItem);

        return menu;
    }

    private WpfMenuItem CreateSkillMenuItem(SkillDefinition skill, string? automationId = null)
    {
        var item = CreateMenuItem(
            skill.Name,
            automationId ?? $"SelectionSkill.{skill.Id:D}");
        item.Icon = new TextBlock
        {
            Text = GetSkillGlyph(skill.IconKey),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return item;
    }

    private WpfMenuItem CreateMenuItem(string header, string automationId)
    {
        var item = new WpfMenuItem
        {
            Header = header,
            Style = (Style)FindResource("ToolbarMenuItemStyle"),
        };
        AutomationProperties.SetName(item, header);
        AutomationProperties.SetAutomationId(item, automationId);
        return item;
    }

    private static string GetSkillGlyph(string iconKey) => iconKey switch
    {
        "Translate" => "文",
        "Summarize" => "≡",
        "Polish" => "✎",
        "Expand" => "+",
        "Rebut" => "↯",
        "Question" => "?",
        "Edit" => "✎",
        "Search" => "⌕",
        _ => "✦",
    };

    private void OnActionMenuClosed(object? sender, RoutedEventArgs e)
    {
        _menuOpen = false;
        if (sender is WpfContextMenu contextMenu)
        {
            contextMenu.Closed -= OnActionMenuClosed;
            if (ReferenceEquals(_actionMenu, contextMenu))
            {
                _actionMenu = null;
            }
            if (ReferenceEquals(IndicatorButton.ContextMenu, contextMenu))
            {
                IndicatorButton.ContextMenu = null;
            }
        }

        CloseToolbar();
    }

    private void CloseActionMenu()
    {
        _menuOpen = false;
        var contextMenu = _actionMenu;
        _actionMenu = null;
        if (contextMenu is null)
        {
            return;
        }

        contextMenu.Closed -= OnActionMenuClosed;
        if (contextMenu.IsOpen)
        {
            contextMenu.IsOpen = false;
        }
        if (ReferenceEquals(IndicatorButton.ContextMenu, contextMenu))
        {
            IndicatorButton.ContextMenu = null;
        }
    }

    private void AllowActivationForFollowUp()
    {
        if (_activationAllowed || _windowHandle == 0)
        {
            return;
        }

        var extendedStyle = GetWindowLongPtr(_windowHandle, ExtendedStyleIndex).ToInt64();
        _ = SetWindowLongPtr(
            _windowHandle,
            ExtendedStyleIndex,
            new nint(extendedStyle & ~NoActivateStyle));
        _activationAllowed = true;
    }

    private void ApplyPhysicalPlacement()
    {
        if (_windowHandle == 0 || _placement is not { } placement)
        {
            return;
        }

        _ = SetWindowPos(
            _windowHandle,
            TopmostHandle,
            placement.PhysicalPosition.X,
            placement.PhysicalPosition.Y,
            placement.PhysicalSize.Width,
            placement.PhysicalSize.Height,
            NoActivateFlag);
    }

    private void InstallMouseHook()
    {
        var callback = Marshal.GetFunctionPointerForDelegate(_mouseHookProcedure);
        _mouseHook = SetWindowsHookEx(
            LowLevelMouseHook,
            callback,
            GetModuleHandle(0),
            0);
    }

    private nint OnLowLevelMouse(int code, nuint message, nint data)
    {
        try
        {
            if (code >= 0 && IsPointerButtonDownMessage(message) && !_closing)
            {
                var mouseData = Marshal.PtrToStructure<LowLevelMouseInput>(data);
                DismissIfOutside(mouseData.Point);
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or
            ObjectDisposedException or TaskCanceledException)
        {
            // Native callbacks must not leak managed dispatch or marshalling failures.
        }

        return CallNextHookEx(_mouseHook, code, message, data);
    }

    private void OnOutsideClickFallbackTimerTick(object? sender, EventArgs e)
    {
        var pointerButtonDown = IsAnyPointerButtonDown();
        if (pointerButtonDown && !_pointerButtonWasDown && GetCursorPos(out var point))
        {
            DismissIfOutside(point);
        }

        _pointerButtonWasDown = pointerButtonDown;
    }

    private void DismissIfOutside(NativePoint point)
    {
        var insideToolbar = _windowHandle != 0 &&
            GetWindowRect(_windowHandle, out var bounds) &&
            bounds.Contains(point);
        if (insideToolbar || IsPointInsideActionMenu(point))
        {
            return;
        }

        Volatile.Write(
            ref s_automaticPopupSuppressedUntil,
            Environment.TickCount64 + OutsideDismissalSuppressionMilliseconds);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(CloseToolbar));
    }

    private static bool IsPointerButtonDownMessage(nuint message) =>
        message is LeftButtonDownMessage or RightButtonDownMessage or MiddleButtonDownMessage;

    private static bool IsAnyPointerButtonDown() =>
        IsKeyDown(VirtualKeyLeftButton) ||
        IsKeyDown(VirtualKeyRightButton) ||
        IsKeyDown(VirtualKeyMiddleButton);

    private static bool IsKeyDown(int virtualKey) =>
        (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private bool IsPointInsideActionMenu(NativePoint point)
    {
        if (_actionMenu is null || !_actionMenu.IsOpen)
        {
            return false;
        }

        if (PresentationSource.FromVisual(_actionMenu) is HwndSource menuSource &&
            menuSource.Handle != 0 &&
            GetWindowRect(menuSource.Handle, out var bounds))
        {
            return bounds.Contains(point);
        }

        return _actionMenu.IsMouseOver;
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is System.Windows.Input.KeyEventArgs { Key: Key.Escape, IsDown: true })
        {
            CloseToolbar();
        }
    }

    private nint WindowMessageHook(
        nint window,
        int message,
        nint wordParameter,
        nint longParameter,
        ref bool handled)
    {
        if (message == MouseActivateMessage && !_activationAllowed)
        {
            handled = true;
            return NoActivateResult;
        }

        if (message == HotKeyMessage && wordParameter == EscapeHotKeyId)
        {
            handled = true;
            CloseToolbar();
        }

        return 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint NativeMouseHookProcedure(int code, nuint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct LowLevelMouseInput(
        NativePoint Point,
        uint MouseData,
        uint Flags,
        uint Time,
        nuint ExtraInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly bool Contains(NativePoint point) =>
            point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint window,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint virtualKey);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int hook,
        nint callback,
        nint module,
        uint threadId);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(
        nint hook,
        int code,
        nuint message,
        nint data);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true)]
    private static extern nint GetModuleHandle(nint moduleName);
}

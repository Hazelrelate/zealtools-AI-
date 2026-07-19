using Microsoft.Win32;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;

namespace SelectionAssistant.App.Theme;

public sealed class SystemThemeService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly System.Windows.Application _application;
    private readonly Dispatcher _dispatcher;
    private bool _disposed;

    public SystemThemeService(System.Windows.Application application)
    {
        _application = application ?? throw new ArgumentNullException(nameof(application));
        _dispatcher = application.Dispatcher;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        ApplyCurrentTheme();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    internal void Apply(bool dark)
    {
        var resources = _application.Resources;
        resources["ToolbarBackgroundBrush"] = FrozenBrush(dark ? "#FF202124" : "#F7FFFFFF");
        resources["ToolbarBorderBrush"] = FrozenBrush(dark ? "#35FFFFFF" : "#24000000");
        resources["ToolbarForegroundBrush"] = FrozenBrush(dark ? "#FFF1F3F4" : "#FF202124");
        resources["ToolbarHoverBrush"] = FrozenBrush(dark ? "#FF303134" : "#FFF0F2F5");
        resources["ToolbarPressedBrush"] = FrozenBrush(dark ? "#FF3C4043" : "#FFE4E8EE");
        resources["ToolbarAccentBrush"] = FrozenBrush(dark ? "#FF37D6C4" : "#FF0F9D91");
        resources["ToolbarAccentSoftBrush"] = FrozenBrush(dark ? "#2637D6C4" : "#1F0F9D91");
        resources["ToolbarAccentHoverBrush"] = FrozenBrush(dark ? "#4037D6C4" : "#330F9D91");
        resources["ToolbarAccentBorderBrush"] = FrozenBrush(dark ? "#B337D6C4" : "#990F9D91");
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || e.Category is not UserPreferenceCategory.General and not UserPreferenceCategory.Color)
        {
            return;
        }

        _ = _dispatcher.BeginInvoke(ApplyCurrentTheme);
    }

    private void ApplyCurrentTheme() => Apply(IsDarkMode());

    private static bool IsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static SolidColorBrush FrozenBrush(string color)
    {
        var brush = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}

using DrawingIcon = System.Drawing.Icon;
using DrawingSystemIcons = System.Drawing.SystemIcons;
using FormsContextMenuStrip = System.Windows.Forms.ContextMenuStrip;
using FormsNotifyIcon = System.Windows.Forms.NotifyIcon;
using FormsToolStripMenuItem = System.Windows.Forms.ToolStripMenuItem;

namespace SelectionAssistant.App.Shell;

public sealed class TrayIconService : IDisposable
{
    private readonly FormsNotifyIcon _notifyIcon;
    private readonly FormsToolStripMenuItem _enabledItem;
    private bool _disposed;

    public TrayIconService(bool enabled)
    {
        _enabledItem = new FormsToolStripMenuItem();
        var recentItem = new FormsToolStripMenuItem("最近记录");
        var settingsItem = new FormsToolStripMenuItem("设置");
        var exitItem = new FormsToolStripMenuItem("退出");
        SetEnabled(enabled);

        _enabledItem.Click += (_, _) => ToggleEnabledRequested?.Invoke(this, EventArgs.Empty);
        recentItem.Click += (_, _) => RecentHistoryRequested?.Invoke(this, EventArgs.Empty);
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        var menu = new FormsContextMenuStrip();
        _ = menu.Items.Add(_enabledItem);
        _ = menu.Items.Add(recentItem);
        _ = menu.Items.Add(settingsItem);
        _ = menu.Items.Add(exitItem);

        _notifyIcon = new FormsNotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = (DrawingIcon)DrawingSystemIcons.Application.Clone(),
            Text = "本地划词助手",
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    public event EventHandler? ToggleEnabledRequested;

    public event EventHandler? RecentHistoryRequested;

    public event EventHandler? SettingsRequested;

    public event EventHandler? ExitRequested;

    public bool IsVisible => _notifyIcon.Visible;

    public void SetEnabled(bool enabled)
    {
        _enabledItem.Checked = enabled;
        _enabledItem.Text = enabled ? "停用助手" : "启用助手";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Icon?.Dispose();
        _notifyIcon.Dispose();
    }
}

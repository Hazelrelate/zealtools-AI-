using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;

namespace SelectionAssistant.App.Result;

public partial class ResultWindow : Window
{
    private readonly bool _autoHideOnExternalForeground;
    private readonly bool _focusFollowUp;
    private bool _closeAllowed;
    private bool _closeInProgress;

    public ResultWindow(
        ResultViewModel viewModel,
        bool focusFollowUp = false,
        bool autoHideOnExternalForeground = true)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        ViewModel = viewModel;
        _focusFollowUp = focusFollowUp;
        _autoHideOnExternalForeground = autoHideOnExternalForeground;
        InitializeComponent();
        DataContext = viewModel;
        ViewModel.CloseRequested += OnCloseRequested;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public ResultViewModel ViewModel { get; }

    public void ShowResult()
    {
        if (!IsVisible)
        {
            Show();
        }

        _ = Activate();
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_focusFollowUp)
        {
            _ = FollowUpInput.Focus();
            Keyboard.Focus(FollowUpInput);
        }
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_autoHideOnExternalForeground || ViewModel.IsPinned)
        {
            return;
        }

        var foreground = GetForegroundWindow();
        if (foreground == 0)
        {
            return;
        }

        _ = GetWindowThreadProcessId(foreground, out var foregroundProcessId);
        if (foregroundProcessId != 0 &&
            foregroundProcessId != ViewModel.Session.Selection.SourceProcessId &&
            foregroundProcessId != Environment.ProcessId)
        {
            Hide();
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_closeAllowed)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        if (_closeInProgress)
        {
            return;
        }

        _closeInProgress = true;
        await ViewModel.CloseAsync();
        _closeAllowed = true;
        _ = Dispatcher.BeginInvoke(Close);
    }

    protected override void OnClosed(EventArgs e)
    {
        ViewModel.CloseRequested -= OnCloseRequested;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        base.OnClosed(e);
    }

    private void OnFollowUpPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!ShouldSendFollowUp(e.Key, Keyboard.Modifiers))
        {
            return;
        }

        e.Handled = true;
        if (ViewModel.SendFollowUpCommand.CanExecute(null))
        {
            ViewModel.SendFollowUpCommand.Execute(null);
        }
    }

    public static bool ShouldSendFollowUp(Key key, ModifierKeys modifiers) =>
        key == Key.Enter && !modifiers.HasFlag(ModifierKeys.Shift);

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(ResultViewModel.IsPinned), StringComparison.Ordinal))
        {
            Topmost = ViewModel.IsPinned;
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute", Justification = "The WPF app does not enable unsafe source-generated interop.")]
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}

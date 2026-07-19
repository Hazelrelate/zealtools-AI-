using SelectionAssistant.App.Result;
using SelectionAssistant.App.Settings;
using SelectionAssistant.App.Shell;
using SelectionAssistant.App.Theme;
using SelectionAssistant.App.Toolbar;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Diagnostics;
using SelectionAssistant.Infrastructure.Persistence;
using SelectionAssistant.Infrastructure.Providers;
using SelectionAssistant.Infrastructure.Security;
using SelectionAssistant.Infrastructure.Selection;
using SelectionAssistant.Infrastructure.Triggering;
using SelectionAssistant.Infrastructure.Windows;
using SelectionAssistant.Infrastructure.Writeback;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using WpfGrid = System.Windows.Controls.Grid;
using WpfRowDefinition = System.Windows.Controls.RowDefinition;
using WpfTextBlock = System.Windows.Controls.TextBlock;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace SelectionAssistant.App;

public sealed class CompositionRoot : IAsyncDisposable
{
    private readonly ClipboardService _clipboard;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly WindowsCredentialVault _credentialVault;
    private readonly IForegroundWindowService _foreground;
    private readonly SqliteHistoryRepository _history;
    private readonly HttpClient _httpClient;
    private readonly PrivacySafeFileLogger _logger;
    private readonly bool _manageStartupRegistration;
    private readonly IProviderHub _providerHub;
    private readonly List<ResultWindow> _resultWindows = [];
    private readonly ISelectionCaptureService _selectionCapture;
    private readonly ISettingsStore _settingsStore;
    private readonly SemaphoreSlim _settingsWindowGate = new(1, 1);
    private readonly SkillRegistry _skillRegistry;
    private readonly StartupRegistrationService _startupRegistration;
    private readonly SystemThemeService _theme;
    private readonly ITriggerService _trigger;
    private readonly ISourceWritebackService _writeback;
    private SettingsWindow? _settingsWindow;
    private ToolbarWindow? _toolbar;
    private bool _disposed;

    private CompositionRoot(
        ISettingsStore settingsStore,
        WindowsCredentialVault credentialVault,
        SqliteHistoryRepository history,
        HttpClient httpClient,
        IProviderHub providerHub,
        IForegroundWindowService foreground,
        ClipboardService clipboard,
        ISelectionCaptureService selectionCapture,
        ISourceWritebackService writeback,
        ITriggerService trigger,
        SkillRegistry skillRegistry,
        StartupRegistrationService startupRegistration,
        PrivacySafeFileLogger logger,
        SystemThemeService theme,
        TrayIconService tray,
        bool manageStartupRegistration)
    {
        _settingsStore = settingsStore;
        _credentialVault = credentialVault;
        _history = history;
        _httpClient = httpClient;
        _providerHub = providerHub;
        _foreground = foreground;
        _clipboard = clipboard;
        _selectionCapture = selectionCapture;
        _writeback = writeback;
        _trigger = trigger;
        _skillRegistry = skillRegistry;
        _startupRegistration = startupRegistration;
        _logger = logger;
        _manageStartupRegistration = manageStartupRegistration;
        _theme = theme;
        Tray = tray;

        _trigger.Triggered += OnTriggered;
        Tray.ToggleEnabledRequested += OnToggleEnabledRequested;
        Tray.RecentHistoryRequested += OnRecentHistoryRequested;
        Tray.SettingsRequested += OnSettingsRequested;
    }

    public TrayIconService Tray { get; }

    public event EventHandler? ExitRequested;

    public static async Task<CompositionRoot> CreateAsync(
        string dataDirectory,
        bool disableTriggers = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var fullDataDirectory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(fullDataDirectory);
        var databasePath = Path.Combine(fullDataDirectory, "history.db");
        await new DatabaseInitializer(databasePath).InitializeAsync(cancellationToken);

        var settingsStore = new JsonSettingsStore(fullDataDirectory);
        var settings = await settingsStore.LoadAsync(cancellationToken);
        var skillRegistry = CreateSkillRegistry(settings.Skills);
        var credentialVault = new WindowsCredentialVault();
        var history = new SqliteHistoryRepository(databasePath);
        var httpClient = ProviderHttpClientFactory.CreateClient();
        var providers = new IChatProvider[]
        {
            new OpenAiResponsesProvider(httpClient, credentialVault),
            new GeminiProvider(httpClient, credentialVault),
            new OpenAiCompatibleProvider(httpClient, credentialVault, ProviderKind.DeepSeek),
            new OllamaProvider(httpClient, credentialVault),
            new OpenAiCompatibleProvider(httpClient, credentialVault, ProviderKind.OpenAiCompatible),
        };
        var providerHub = new ProviderHub(settingsStore, providers);
        var application = System.Windows.Application.Current ??
            throw new InvalidOperationException("WPF 应用尚未初始化。");
        try
        {
            return await application.Dispatcher.InvokeAsync(() =>
            {
                ClipboardService? clipboard = null;
                TriggerCoordinator? trigger = null;
                PrivacySafeFileLogger? logger = null;
                SystemThemeService? theme = null;
                TrayIconService? tray = null;
                try
                {
                    var foreground = new ForegroundWindowService(TimeProvider.System);
                    clipboard = new ClipboardService();
                    var keyboard = new SendInputKeyboard();
                    var capture = new SelectionCaptureService(
                        clipboard,
                        keyboard,
                        foreground,
                        TimeProvider.System);
                    var writeback = new SourceWritebackService(
                        clipboard,
                        keyboard,
                        foreground,
                        capture,
                        TimeProvider.System);
                    trigger = new TriggerCoordinator(
                        new GlobalHotKeyService(),
                        new MouseSelectionHook(application.Dispatcher),
                        foreground,
                        TimeProvider.System,
                        Process.GetCurrentProcess().ProcessName,
                        application.Dispatcher);
                    var executablePath = Environment.ProcessPath ??
                        throw new InvalidOperationException("无法确定应用程序路径。");
                    var startup = new StartupRegistrationService(executablePath);
                    logger = new PrivacySafeFileLogger(Path.Combine(fullDataDirectory, "logs"));
                    theme = new SystemThemeService(application);
                    tray = new TrayIconService(settings.Enabled && !disableTriggers);
                    var root = new CompositionRoot(
                        settingsStore,
                        credentialVault,
                        history,
                        httpClient,
                        providerHub,
                        foreground,
                        clipboard,
                        capture,
                        writeback,
                        trigger,
                        skillRegistry,
                        startup,
                        logger,
                        theme,
                        tray,
                        manageStartupRegistration: !disableTriggers);
                    tray.ExitRequested += root.OnTrayExitRequested;

                    var effectiveSettings = disableTriggers
                        ? settings with { Enabled = false }
                        : settings;
                    trigger.Start(effectiveSettings);
                    if (!disableTriggers)
                    {
                        startup.SetEnabled(settings.StartWithWindows);
                    }

                    return root;
                }
                catch
                {
                    tray?.Dispose();
                    trigger?.Dispose();
                    theme?.Dispose();
                    clipboard?.Dispose();
                    logger?.Dispose();
                    throw;
                }
            }, DispatcherPriority.Send, cancellationToken);
        }
        catch
        {
            history.Dispose();
            httpClient.Dispose();
            throw;
        }
    }

    public async Task ShowSettingsAsync(bool skillsPage = false, bool historyPage = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _settingsWindowGate.WaitAsync();
        try
        {
            if (_settingsWindow is not null)
            {
                if (skillsPage)
                {
                    _settingsWindow.SelectSkillsPage();
                }
                else if (historyPage)
                {
                    _settingsWindow.SelectHistoryPage();
                }

                _settingsWindow.Show();
                _ = _settingsWindow.Activate();
                return;
            }

            var viewModel = await SettingsViewModel.LoadAsync(
                _settingsStore,
                _credentialVault,
                _providerHub,
                _skillRegistry,
                _history,
                _trigger,
                new MessageBoxConfirmationService(),
                new HistorySessionOpener(OpenHistorySession),
                new TimeProviderSettingsDelay(TimeProvider.System));
            await viewModel.History.RefreshAsync();
            var window = new SettingsWindow(viewModel);
            if (skillsPage)
            {
                window.SelectSkillsPage();
            }
            else if (historyPage)
            {
                window.SelectHistoryPage();
            }

            _settingsWindow = window;
            window.Closed += async (_, _) =>
            {
                _settingsWindow = null;
                await ApplyPostSettingsStateAsync();
            };
            window.Show();
            _ = window.Activate();
        }
        finally
        {
            _settingsWindowGate.Release();
        }
    }

    public async Task LogExceptionTypeAsync(string module, Exception exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(module);
        ArgumentNullException.ThrowIfNull(exception);
        try
        {
            await _logger.WriteAsync(new DiagnosticEvent(
                TimeProvider.System.GetLocalNow(),
                module,
                string.Empty,
                exception.GetType().Name,
                null));
        }
        catch (Exception loggingException) when (loggingException is not OutOfMemoryException)
        {
            // Diagnostics must never recursively crash the application.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _trigger.Triggered -= OnTriggered;
        _trigger.Stop();
        await _captureGate.WaitAsync();
        _captureGate.Release();
        await _settingsWindowGate.WaitAsync();
        _settingsWindowGate.Release();
        ToolbarWindow.CloseActiveToolbar();
        _toolbar = null;

        foreach (var window in _resultWindows.ToArray())
        {
            await window.ViewModel.CloseAsync();
            window.Close();
        }

        _resultWindows.Clear();
        _settingsWindow?.Close();
        _settingsWindow = null;

        Tray.ToggleEnabledRequested -= OnToggleEnabledRequested;
        Tray.RecentHistoryRequested -= OnRecentHistoryRequested;
        Tray.SettingsRequested -= OnSettingsRequested;
        Tray.ExitRequested -= OnTrayExitRequested;
        Tray.Dispose();
        _trigger.Dispose();
        _theme.Dispose();
        _clipboard.Dispose();
        _history.Dispose();
        _httpClient.Dispose();
        _logger.Dispose();
        _captureGate.Dispose();
        _settingsWindowGate.Dispose();
    }

    private async void OnTriggered(object? sender, TriggerContext trigger)
    {
        if (trigger.Cause == TriggerCause.MouseUp &&
            ToolbarWindow.IsAutomaticPopupSuppressed)
        {
            return;
        }

        if (!_captureGate.Wait(0))
        {
            return;
        }

        try
        {
            var capture = await _selectionCapture.CaptureAsync(trigger, CancellationToken.None);
            switch (capture.Status)
            {
                case SelectionCaptureStatus.Empty:
                    return;
                case SelectionCaptureStatus.Oversized:
                    ShowOversizedNotice(capture.CharacterCount);
                    return;
                case SelectionCaptureStatus.Success when capture.Selection is not null:
                    await ShowToolbarAsync(capture.Selection);
                    return;
                case SelectionCaptureStatus.Failed:
                    await _logger.WriteAsync(new DiagnosticEvent(
                        TimeProvider.System.GetLocalNow(),
                        "SelectionCapture",
                        string.Empty,
                        capture.Failure.ToString(),
                        null));
                    return;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await LogExceptionTypeAsync("SelectionCapture", exception);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task ShowToolbarAsync(SelectionContext selection, Guid? selectedProviderId = null)
    {
        var settings = await _settingsStore.LoadAsync();
        var enabledProviders = settings.ProviderProfiles.Where(profile => profile.IsEnabled).ToArray();
        selectedProviderId ??= settings.DefaultProviderId is { } defaultId &&
            enabledProviders.Any(profile => profile.Id == defaultId)
                ? defaultId
                : enabledProviders.FirstOrDefault()?.Id;
        var selectedName = enabledProviders.FirstOrDefault(profile => profile.Id == selectedProviderId)?.DisplayName;
        var viewModel = new ToolbarViewModel(
            _skillRegistry,
            enabledProviders.Select(profile => profile.DisplayName),
            selectedName);
        var toolbar = new ToolbarWindow(viewModel);
        _toolbar = toolbar;
        viewModel.SkillChosen += (_, skill) =>
            _ = OpenResultAsync(selection, skill, selectedProviderId, settings);
        viewModel.FreeQuestionChosen += (_, _) =>
            _ = OpenResultAsync(
                selection,
                BuiltInSkills.All.Single(skill => skill.Id == BuiltInSkillIds.FreeQuestion),
                selectedProviderId,
                settings);
        viewModel.ProviderSwitchRequested += (_, args) =>
        {
            var provider = enabledProviders.FirstOrDefault(candidate =>
                string.Equals(candidate.DisplayName, args.ProviderName, StringComparison.Ordinal));
            if (provider is not null)
            {
                _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(
                    new Action(() => _ = ShowToolbarAsync(selection, provider.Id)));
            }
        };
        viewModel.SkillManagementRequested += (_, _) => _ = ShowSettingsAsync(skillsPage: true);
        viewModel.SettingsRequested += (_, _) => _ = ShowSettingsAsync();
        toolbar.Closed += (_, _) =>
        {
            if (ReferenceEquals(_toolbar, toolbar))
            {
                _toolbar = null;
            }
        };
        toolbar.ShowAt(selection.MousePosition);
    }

    private async Task OpenResultAsync(
        SelectionContext selection,
        SkillDefinition skill,
        Guid? selectedProviderId,
        AppSettings settings)
    {
        var enabledProviders = settings.ProviderProfiles.Where(profile => profile.IsEnabled).ToArray();
        var providerId = selectedProviderId is { } selected &&
            enabledProviders.Any(profile => profile.Id == selected)
                ? selected
                : enabledProviders.FirstOrDefault()?.Id ?? Guid.Empty;
        if (providerId == Guid.Empty && skill.Id != BuiltInSkillIds.FreeQuestion)
        {
            await ShowSettingsAsync();
            return;
        }

        var session = new Core.Sessions.ResultSession(
            selection,
            settings.DefaultProviderId ?? providerId,
            settings.ProviderProfiles,
            settings.TranslationTarget,
            _providerHub,
            _history);
        if (providerId != Guid.Empty && providerId != session.ActiveProviderId)
        {
            session.ChangeProvider(providerId);
        }

        var viewModel = new ResultViewModel(
            session,
            skill.Name,
            enabledProviders
                .Select(profile => new ResultProviderOption(profile.Id, profile.DisplayName, profile.Model))
                .ToArray(),
            _clipboard,
            _writeback);
        var window = new ResultWindow(
            viewModel,
            focusFollowUp: skill.Id == BuiltInSkillIds.FreeQuestion);
        _resultWindows.Add(window);
        window.Closed += (_, _) => _resultWindows.Remove(window);
        window.ShowResult();
        await viewModel.GenerateAsync(skill);
    }

    private async Task ApplyPostSettingsStateAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var settings = await _settingsStore.LoadAsync();
            if (_manageStartupRegistration)
            {
                _startupRegistration.SetEnabled(settings.StartWithWindows);
            }
            Tray.SetEnabled(settings.Enabled);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await LogExceptionTypeAsync("Settings", exception);
        }
    }

    private async void OnToggleEnabledRequested(object? sender, EventArgs e)
    {
        try
        {
            var settings = await _settingsStore.LoadAsync();
            var updated = settings with { Enabled = !settings.Enabled };
            _trigger.Reconfigure(updated);
            try
            {
                await _settingsStore.SaveAsync(updated);
            }
            catch
            {
                _trigger.Reconfigure(settings);
                throw;
            }

            Tray.SetEnabled(updated.Enabled);
            if (!updated.Enabled)
            {
                ToolbarWindow.CloseActiveToolbar();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await LogExceptionTypeAsync("TrayToggle", exception);
        }
    }

    private void OnRecentHistoryRequested(object? sender, EventArgs e) =>
        _ = ShowSettingsAsync(historyPage: true);

    private void OnSettingsRequested(object? sender, EventArgs e) => _ = ShowSettingsAsync();

    private void OnTrayExitRequested(object? sender, EventArgs e) =>
        ExitRequested?.Invoke(this, EventArgs.Empty);

    private static void ShowOversizedNotice(int characterCount)
    {
        var window = new Window
        {
            Title = "划词助手结果",
            Width = 420,
            Height = 220,
            MinWidth = 360,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new WpfTextBlock
            {
                Margin = new Thickness(24),
                TextWrapping = TextWrapping.Wrap,
                Text = $"当前选区包含 {characterCount:N0} 个字符，超过 100,000 字符上限。请缩小选区后重试。",
            },
        };
        window.Show();
        _ = window.Activate();
    }

    private static SkillRegistry CreateSkillRegistry(IReadOnlyList<SkillDefinition> persisted)
    {
        var registry = SkillRegistry.CreateDefault();
        foreach (var skill in persisted)
        {
            if (registry.All.Any(current => current.Id == skill.Id))
            {
                registry.Update(skill);
            }
            else
            {
                registry.Add(skill);
            }
        }

        registry.Reorder(persisted.Select(skill => skill.Id).ToArray());
        return registry;
    }

    private static void OpenHistorySession(HistorySession session)
    {
        var turns = string.Join(
            Environment.NewLine + Environment.NewLine,
            session.Turns.Select(turn => $"{turn.Role}: {turn.Content}"));
        var window = new Window
        {
            Title = $"历史记录 · {session.SkillName}",
            Width = 520,
            Height = 580,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new WpfGrid
            {
                Margin = new Thickness(16),
                RowDefinitions =
                {
                    new WpfRowDefinition { Height = GridLength.Auto },
                    new WpfRowDefinition { Height = new GridLength(1, GridUnitType.Star) },
                },
                Children =
                {
                    new WpfTextBox
                    {
                        Text = session.SelectionText,
                        IsReadOnly = true,
                        TextWrapping = TextWrapping.Wrap,
                        MaxHeight = 120,
                        Margin = new Thickness(0, 0, 0, 12),
                    },
                    new WpfTextBox
                    {
                        Text = turns,
                        IsReadOnly = true,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                    },
                },
            },
        };
        WpfGrid.SetRow(((WpfGrid)window.Content).Children[1], 1);
        window.Show();
        _ = window.Activate();
    }

    private sealed class MessageBoxConfirmationService : ISettingsConfirmationService
    {
        public Task<bool> ConfirmAsync(
            SettingsConfirmationKind kind,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = kind == SettingsConfirmationKind.DeleteAllCredentials
                ? "确定删除本应用保存的全部模型凭据吗？"
                : "确定清空全部历史记录吗？";
            var result = System.Windows.MessageBox.Show(
                message,
                "请确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            return Task.FromResult(result == MessageBoxResult.Yes);
        }
    }

    private sealed class HistorySessionOpener(Action<HistorySession> open) : IHistorySessionOpener
    {
        public void Open(HistorySession session) => open(session);
    }
}

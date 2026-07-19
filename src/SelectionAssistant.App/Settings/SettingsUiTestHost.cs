using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Core.Windows;
using System.Windows;

namespace SelectionAssistant.App.Settings;

internal static class SettingsUiTestHost
{
    public static void Start(System.Windows.Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _ = StartAsync(application);
    }

    private static async Task StartAsync(System.Windows.Application application)
    {
        try
        {
            var providerId = Guid.Parse("11111111-1111-4111-8111-111111111111");
            var settings = AppSettings.CreateDefault() with
            {
                ProviderProfiles =
                [
                    new ProviderProfile(
                        providerId,
                        "测试模型",
                        ProviderKind.OpenAi,
                        new Uri("https://example.test/v1/"),
                        "test-model",
                        $"SelectionAssistant/Providers/{providerId:D}",
                        true),
                ],
                DefaultProviderId = providerId,
            };
            var history = new TestHistoryRepository();
            var viewModel = await SettingsViewModel.LoadAsync(
                new TestSettingsStore(settings),
                new TestCredentialVault(),
                new TestProviderHub(),
                SkillRegistry.CreateDefault(),
                history,
                new TestTriggerService(),
                new TestConfirmationService(),
                new TestHistoryOpener(),
                new ImmediateSettingsDelay());
            await viewModel.History.RefreshAsync();

            var window = new SettingsWindow(viewModel);
            application.MainWindow = window;
            window.Closed += (_, _) => application.Shutdown();
            window.Show();
            _ = window.Activate();
        }
        catch (Exception)
        {
            application.Shutdown(-1);
        }
    }

    private sealed class TestSettingsStore(AppSettings settings) : ISettingsStore
    {
        private AppSettings _settings = settings;

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_settings);

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            _settings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class TestCredentialVault : ICredentialVault
    {
        public Task WriteAsync(string target, string secret, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<string?> ReadAsync(string target, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("设置界面不得读取密钥明文。");

        public Task DeleteAsync(string target, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task DeleteAllAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class TestProviderHub : IProviderHub
    {
        public async IAsyncEnumerable<ProviderDelta> StreamAsync(
            Guid profileId,
            ProviderRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<ConnectionTestResult> TestConnectionAsync(
            Guid profileId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestResult(true, null));
    }

    private sealed class TestTriggerService : ITriggerService
    {
        public event EventHandler<TriggerContext>? Triggered
        {
            add { }
            remove { }
        }

        public void Start(AppSettings settings) { }

        public void Reconfigure(AppSettings settings) { }

        public void Stop() { }

        public void Dispose() { }
    }

    private sealed class TestConfirmationService : ISettingsConfirmationService
    {
        public Task<bool> ConfirmAsync(
            SettingsConfirmationKind kind,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class TestHistoryOpener : IHistorySessionOpener
    {
        public void Open(HistorySession session) { }
    }

    private sealed class ImmediateSettingsDelay : ISettingsDelay
    {
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class TestHistoryRepository : IHistoryRepository
    {
        private readonly HistorySession _session = new(
            Guid.Parse("33333333-3333-4333-8333-333333333333"),
            new DateTimeOffset(2026, 7, 19, 8, 0, 0, TimeSpan.Zero),
            "notepad",
            "解释",
            "测试模型",
            "测试选区",
            [new ConversationTurn(ChatRole.Assistant, "测试回答")]);

        public Task AddAsync(HistorySession session, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<HistorySessionSummary>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyList<HistorySessionSummary> rows =
            [
                new HistorySessionSummary(
                    _session.Id,
                    _session.CreatedAt,
                    _session.SourceProcess,
                    _session.SkillName,
                    _session.ProviderDisplayName,
                    _session.SelectionText),
            ];
            return Task.FromResult(rows);
        }

        public Task<HistorySession?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<HistorySession?>(id == _session.Id ? _session : null);

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(1);
    }
}

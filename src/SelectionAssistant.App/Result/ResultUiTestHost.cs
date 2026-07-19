using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Sessions;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Core.Windows;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;

namespace SelectionAssistant.App.Result;

internal static class ResultUiTestHost
{
    private static readonly Guid DefaultProviderId =
        Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid AlternateProviderId =
        Guid.Parse("22222222-2222-4222-8222-222222222222");

    public static void Start(System.Windows.Application application, IReadOnlyList<string> args)
    {
        var scenario = ReadScenario(args);
        var provider = new TestProviderHub(scenario);
        var clipboard = new TestClipboardService();
        var writeback = new TestWritebackService();
        var profiles = CreateProfiles();
        var session = new ResultSession(
            new SelectionContext(
                "用于结果窗口测试的选区",
                new NativeWindowHandle((nint)1),
                "SelectionAssistant.App",
                checked((uint)Environment.ProcessId),
                1,
                new ScreenPoint(800, 400),
                DateTimeOffset.UtcNow),
            DefaultProviderId,
            profiles,
            "auto",
            provider,
            new TestHistoryRepository());
        var freeQuestion = string.Equals(scenario, "free", StringComparison.Ordinal);
        var skill = BuiltInSkills.All.Single(candidate => candidate.Id ==
            (freeQuestion ? BuiltInSkillIds.FreeQuestion : BuiltInSkillIds.Explain));
        var viewModel = new ResultViewModel(
            session,
            skill.Name,
            profiles.Select(profile => new ResultProviderOption(
                profile.Id,
                profile.DisplayName,
                profile.Model)).ToArray(),
            clipboard,
            writeback);
        var window = new ResultWindow(
            viewModel,
            focusFollowUp: freeQuestion,
            autoHideOnExternalForeground: false);

        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        application.MainWindow = window;

        void UpdateProbe()
        {
            if (!window.Dispatcher.CheckAccess())
            {
                _ = window.Dispatcher.BeginInvoke(UpdateProbe);
                return;
            }

            AutomationProperties.SetItemStatus(
                window,
                $"ProviderCalls={provider.CallCount};" +
                $"Clipboard={clipboard.Text};" +
                $"Replace={writeback.ReplaceCallCount};" +
                $"Insert={writeback.InsertCallCount};" +
                $"Pinned={viewModel.IsPinned};" +
                $"WindowTopmost={window.Topmost}");
        }

        provider.Changed += (_, _) => UpdateProbe();
        clipboard.Changed += (_, _) => UpdateProbe();
        writeback.Changed += (_, _) => UpdateProbe();
        viewModel.PropertyChanged += (_, _) => UpdateProbe();
        window.Closed += (_, _) => application.Shutdown();
        window.Loaded += async (_, _) =>
        {
            UpdateProbe();
            await viewModel.GenerateAsync(skill);
            UpdateProbe();
        };
        window.ShowResult();
    }

    private static string ReadScenario(IReadOnlyList<string> args)
    {
        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], "--ui-test-result", StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return "stream";
    }

    private static ProviderProfile[] CreateProfiles() =>
    [
        new ProviderProfile(
            DefaultProviderId,
            "默认模型",
            ProviderKind.OpenAi,
            new Uri("https://result.test"),
            "default-model",
            "unused-default",
            true),
        new ProviderProfile(
            AlternateProviderId,
            "备用模型",
            ProviderKind.Gemini,
            new Uri("https://result.test"),
            "alternate-model",
            "unused-alternate",
            true),
    ];

    private sealed class TestProviderHub(string scenario) : IProviderHub
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public event EventHandler? Changed;

        public async IAsyncEnumerable<ProviderDelta> StreamAsync(
            Guid profileId,
            ProviderRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            _ = profileId;
            _ = request;
            var call = Interlocked.Increment(ref _callCount);
            Changed?.Invoke(this, EventArgs.Empty);

            var deltas = call > 1
                ? new[] { "追问", "回答" }
                : CreateInitialDeltas(scenario);
            if (call == 1)
            {
                await Task.Delay(250, cancellationToken);
            }

            foreach (var delta in deltas)
            {
                await Task.Delay(30, cancellationToken);
                yield return new ProviderDelta(delta);
            }
        }

        public Task<ConnectionTestResult> TestConnectionAsync(
            Guid profileId,
            CancellationToken cancellationToken)
        {
            _ = profileId;
            _ = cancellationToken;
            return Task.FromResult(new ConnectionTestResult(true, null));
        }

        private static string[] CreateInitialDeltas(string currentScenario) =>
            currentScenario switch
            {
                "stop" => Enumerable.Range(1, 300)
                    .Select(index => $"片段{index:D2}")
                    .ToArray(),
                "actions" => ["完整", "答案"],
                _ => ["第一段", "第二段", "第三段"],
            };
    }

    private sealed class TestClipboardService : IClipboardService
    {
        public string Text { get; private set; } = string.Empty;

        public event EventHandler? Changed;

        public IClipboardSnapshot CaptureSnapshot() => new TestClipboardSnapshot();

        public string? GetUnicodeText() => Text;

        public void SetText(string text)
        {
            Text = text;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class TestClipboardSnapshot : IClipboardSnapshot
    {
        public void Restore()
        {
        }
    }

    private sealed class TestWritebackService : ISourceWritebackService
    {
        public int ReplaceCallCount { get; private set; }

        public int InsertCallCount { get; private set; }

        public event EventHandler? Changed;

        public Task<WritebackResult> ReplaceAsync(
            SelectionContext original,
            string result,
            CancellationToken cancellationToken)
        {
            _ = original;
            _ = result;
            _ = cancellationToken;
            ReplaceCallCount++;
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(new WritebackResult(true, false, WritebackFailureKind.None));
        }

        public Task<WritebackResult> InsertAsync(
            SelectionContext original,
            string result,
            CancellationToken cancellationToken)
        {
            _ = original;
            _ = result;
            _ = cancellationToken;
            InsertCallCount++;
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(new WritebackResult(true, false, WritebackFailureKind.None));
        }
    }

    private sealed class TestHistoryRepository : IHistoryRepository
    {
        public Task AddAsync(
            HistorySession session,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<HistorySessionSummary>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistorySessionSummary>>([]);

        public Task<HistorySession?> GetAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<HistorySession?>(null);

        public Task DeleteAsync(
            Guid id,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ClearAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}

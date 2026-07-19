using System.Runtime.CompilerServices;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Sessions;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;

namespace SelectionAssistant.Core.Tests.Sessions;

[TestClass]
public sealed class ResultSessionTests
{
    [TestMethod]
    public async Task Generate_AppendsDeltas_StopCancels_AndKeepsPartialText()
    {
        var provider = RecordingProviderHub.Controlled("第一段", "第二段");
        await using var session = SessionFixtures.Create(provider);

        var generation = session.GenerateAsync(
            SessionFixtures.ExplainSkill(),
            CancellationToken.None);
        await provider.WaitForFirstDeltaAsync();
        session.Stop();
        await generation;

        Assert.AreEqual("第一段", session.OutputText);
        Assert.AreEqual(ResultSessionState.Cancelled, session.State);
        Assert.AreEqual("第一段", session.Turns[^1].Content);
    }

    [TestMethod]
    public async Task Generate_ExternalCancellation_KeepsPartialTextAndCancels()
    {
        var provider = RecordingProviderHub.Controlled("partial", "unreachable");
        await using var session = SessionFixtures.Create(provider);
        using var cancellation = new CancellationTokenSource();

        var generation = session.GenerateAsync(
            SessionFixtures.ExplainSkill(),
            cancellation.Token);
        await provider.WaitForFirstDeltaAsync();
        cancellation.Cancel();
        await generation;

        Assert.AreEqual("partial", session.OutputText);
        Assert.AreEqual(ResultSessionState.Cancelled, session.State);
    }

    [TestMethod]
    public async Task Generate_ProviderFailure_KeepsPartialTextAndFails()
    {
        var provider = RecordingProviderHub.FailingAfter("partial");
        await using var session = SessionFixtures.Create(provider);

        await session.GenerateAsync(SessionFixtures.ExplainSkill(), CancellationToken.None);

        Assert.AreEqual("partial", session.OutputText);
        Assert.AreEqual(ResultSessionState.Failed, session.State);
        Assert.AreEqual("partial", session.Turns[^1].Content);
    }

    [TestMethod]
    public async Task FreeQuestion_OpensAwaitingSessionWithoutCallingProvider()
    {
        var provider = RecordingProviderHub.Immediate("unused");
        await using var session = SessionFixtures.Create(provider);

        await session.GenerateAsync(
            SessionFixtures.FreeQuestionSkill(),
            CancellationToken.None);

        Assert.AreEqual(0, provider.CallCount);
        Assert.AreEqual(ResultSessionState.AwaitingQuestion, session.State);
        Assert.IsEmpty(session.Turns);
    }

    [TestMethod]
    public async Task ChangeProvider_AffectsOnlyThisSessionAndNextRequest()
    {
        var provider = RecordingProviderHub.Immediate("answer");
        await using var session = SessionFixtures.Create(provider);

        session.ChangeProvider(SessionFixtures.SecondProviderId);

        Assert.AreEqual(SessionFixtures.DefaultProviderId, session.GlobalDefaultProviderId);
        Assert.AreEqual(SessionFixtures.SecondProviderId, session.ActiveProviderId);
        Assert.AreEqual(0, provider.CallCount);

        await session.GenerateAsync(SessionFixtures.ExplainSkill(), CancellationToken.None);
        Assert.AreEqual(SessionFixtures.SecondProviderId, provider.Requests[0].ProfileId);
        Assert.AreEqual("second-model", provider.Requests[0].Request.Model);
    }

    [TestMethod]
    public async Task Regenerate_ClearsOutputButPreservesTurnsAndDoesNotSend()
    {
        var provider = RecordingProviderHub.Immediate("answer");
        await using var session = SessionFixtures.Create(provider);
        await session.GenerateAsync(SessionFixtures.ExplainSkill(), CancellationToken.None);
        var existingTurns = session.Turns.ToArray();

        await session.RegenerateAsync(CancellationToken.None);

        Assert.AreEqual(1, provider.CallCount);
        Assert.AreEqual(string.Empty, session.OutputText);
        Assert.AreEqual(ResultSessionState.Idle, session.State);
        CollectionAssert.AreEqual(existingTurns, session.Turns.ToArray());
    }

    [TestMethod]
    public async Task Ask_IncludesExistingConversationAndAppendsQuestionAndAnswer()
    {
        var provider = RecordingProviderHub.Immediate("initial", "follow-up");
        await using var session = SessionFixtures.Create(provider);
        await session.GenerateAsync(SessionFixtures.ExplainSkill(), CancellationToken.None);

        await session.AskAsync("  why?  ", CancellationToken.None);

        Assert.AreEqual(2, provider.CallCount);
        Assert.AreEqual("follow-up", session.OutputText);
        Assert.AreEqual(ResultSessionState.Completed, session.State);
        Assert.AreEqual(ChatRole.User, session.Turns[^2].Role);
        Assert.AreEqual("why?", session.Turns[^2].Content);
        Assert.AreEqual(new ConversationTurn(ChatRole.Assistant, "follow-up"), session.Turns[^1]);
        CollectionAssert.Contains(
            provider.Requests[1].Request.Messages.ToArray(),
            new ConversationTurn(ChatRole.Assistant, "initial"));
    }

    [TestMethod]
    public async Task Close_WithConversation_SavesHistoryExactlyOnce()
    {
        var provider = RecordingProviderHub.Immediate("answer");
        var history = new RecordingHistoryRepository();
        await using var session = SessionFixtures.Create(provider, history);
        var skill = SessionFixtures.ExplainSkill();
        await session.GenerateAsync(skill, CancellationToken.None);

        await Task.WhenAll(session.CloseAsync(), session.CloseAsync());
        await session.DisposeAsync();

        Assert.AreEqual(1, history.AddCallCount);
        Assert.IsNotNull(history.LastSession);
        Assert.AreEqual(skill.Name, history.LastSession.SkillName);
        Assert.AreEqual("default-provider", history.LastSession.ProviderDisplayName);
        CollectionAssert.AreEqual(session.Turns.ToArray(), history.LastSession.Turns.ToArray());
    }

    [TestMethod]
    public async Task Close_AfterFreeQuestionWithoutConversation_DoesNotSaveHistory()
    {
        var provider = RecordingProviderHub.Immediate("unused");
        var history = new RecordingHistoryRepository();
        await using var session = SessionFixtures.Create(provider, history);
        await session.GenerateAsync(
            SessionFixtures.FreeQuestionSkill(),
            CancellationToken.None);

        await session.CloseAsync();

        Assert.AreEqual(0, history.AddCallCount);
    }

    [TestMethod]
    public async Task Close_WhenHistorySaveFails_StillCompletesAndDoesNotRetry()
    {
        var provider = RecordingProviderHub.Immediate("answer");
        var history = new RecordingHistoryRepository
        {
            SaveException = new InvalidOperationException("sensitive body must not be logged"),
        };
        await using var session = SessionFixtures.Create(provider, history);
        await session.GenerateAsync(SessionFixtures.ExplainSkill(), CancellationToken.None);

        await session.CloseAsync();
        await session.CloseAsync();

        Assert.AreEqual(1, history.AddCallCount);
    }

    private sealed class SessionFixtures
    {
        public static readonly Guid DefaultProviderId =
            Guid.Parse("11111111-1111-4111-8111-111111111111");
        public static readonly Guid SecondProviderId =
            Guid.Parse("22222222-2222-4222-8222-222222222222");

        public static ResultSession Create(
            RecordingProviderHub provider,
            RecordingHistoryRepository? history = null) =>
            new(
                new SelectionContext(
                    "selected text",
                    new NativeWindowHandle((nint)7),
                    "notepad",
                    123u,
                    456u,
                    new ScreenPoint(10, 20),
                    new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)),
                DefaultProviderId,
                [
                    new ProviderProfile(
                        DefaultProviderId,
                        "default-provider",
                        ProviderKind.OpenAi,
                        new Uri("https://example.test"),
                        "default-model",
                        "default-credential",
                        true),
                    new ProviderProfile(
                        SecondProviderId,
                        "second-provider",
                        ProviderKind.Gemini,
                        new Uri("https://example.test"),
                        "second-model",
                        "second-credential",
                        true),
                ],
                "auto",
                provider,
                history ?? new RecordingHistoryRepository());

        public static SkillDefinition ExplainSkill() =>
            BuiltInSkills.All.Single(skill => skill.Id == BuiltInSkillIds.Explain);

        public static SkillDefinition FreeQuestionSkill() =>
            BuiltInSkills.All.Single(skill => skill.Id == BuiltInSkillIds.FreeQuestion);
    }

    private sealed class RecordingProviderHub : IProviderHub
    {
        private readonly Queue<ResponseScript> _scripts;
        private readonly TaskCompletionSource<bool> _firstDelta = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        private RecordingProviderHub(IEnumerable<ResponseScript> scripts)
        {
            _scripts = new Queue<ResponseScript>(scripts);
        }

        public int CallCount { get; private set; }

        public List<RecordedRequest> Requests { get; } = [];

        public static RecordingProviderHub Immediate(params string[] responses) =>
            new(responses.Select(response => new ResponseScript([response], false, null)));

        public static RecordingProviderHub Controlled(params string[] deltas) =>
            new([new ResponseScript(deltas, true, null)]);

        public static RecordingProviderHub FailingAfter(string delta) =>
            new([new ResponseScript([delta], false, new InvalidOperationException("provider failed"))]);

        public async IAsyncEnumerable<ProviderDelta> StreamAsync(
            Guid profileId,
            ProviderRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            CallCount++;
            Requests.Add(new RecordedRequest(profileId, request));
            var script = _scripts.Count > 0
                ? _scripts.Dequeue()
                : new ResponseScript([], false, null);

            for (var index = 0; index < script.Deltas.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ProviderDelta(script.Deltas[index]);
                if (index == 0)
                {
                    _firstDelta.TrySetResult(true);
                    if (script.HoldAfterFirst)
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    }
                }
            }

            if (script.Failure is not null)
            {
                throw script.Failure;
            }
        }

        public Task<ConnectionTestResult> TestConnectionAsync(
            Guid profileId,
            CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestResult(true, null));

        public Task<bool> WaitForFirstDeltaAsync() =>
            _firstDelta.Task.WaitAsync(TimeSpan.FromSeconds(5));

        private sealed record ResponseScript(
            string[] Deltas,
            bool HoldAfterFirst,
            Exception? Failure);
    }

    private sealed record RecordedRequest(Guid ProfileId, ProviderRequest Request);

    private sealed class RecordingHistoryRepository : IHistoryRepository
    {
        public int AddCallCount { get; private set; }

        public Exception? SaveException { get; init; }

        public HistorySession? LastSession { get; private set; }

        public Task AddAsync(
            HistorySession session,
            CancellationToken cancellationToken = default)
        {
            AddCallCount++;
            LastSession = session;
            return SaveException is null
                ? Task.CompletedTask
                : Task.FromException(SaveException);
        }

        public Task<IReadOnlyList<HistorySessionSummary>> SearchAsync(
            string query,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<HistorySessionSummary>>([]);

        public Task<HistorySession?> GetAsync(
            Guid id,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<HistorySession?>(null);

        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ClearAsync(CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}

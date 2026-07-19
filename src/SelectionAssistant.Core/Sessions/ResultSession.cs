using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;

namespace SelectionAssistant.Core.Sessions;

public enum ResultSessionState
{
    Idle,
    AwaitingQuestion,
    Streaming,
    Completed,
    Cancelled,
    Failed,
}

public sealed class ResultSession : IAsyncDisposable
{
    private readonly IHistoryRepository _historyRepository;
    private readonly Guid _historySessionId = Guid.NewGuid();
    private readonly IProviderHub _providerHub;
    private readonly Dictionary<Guid, ProviderProfile> _providerProfiles;
    private readonly object _sync = new();
    private readonly List<ConversationTurn> _turns = [];
    private readonly ReadOnlyCollection<ConversationTurn> _visibleTurns;
    private readonly string _translationTarget;
    private CancellationTokenSource? _requestCancellation;
    private Task? _closeTask;
    private string _skillName = string.Empty;
    private int _requestVersion;
    private bool _closed;

    public ResultSession(
        SelectionContext selection,
        Guid globalDefaultProviderId,
        IReadOnlyList<ProviderProfile> providerProfiles,
        string translationTarget,
        IProviderHub providerHub,
        IHistoryRepository historyRepository)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(providerProfiles);
        ArgumentNullException.ThrowIfNull(translationTarget);
        ArgumentNullException.ThrowIfNull(providerHub);
        ArgumentNullException.ThrowIfNull(historyRepository);

        Selection = selection;
        GlobalDefaultProviderId = globalDefaultProviderId;
        ActiveProviderId = globalDefaultProviderId;
        _providerProfiles = providerProfiles.ToDictionary(profile => profile.Id);
        _translationTarget = translationTarget;
        _providerHub = providerHub;
        _historyRepository = historyRepository;
        _visibleTurns = _turns.AsReadOnly();
    }

    public SelectionContext Selection { get; }

    public Guid GlobalDefaultProviderId { get; }

    public Guid ActiveProviderId { get; private set; }

    public string OutputText { get; private set; } = string.Empty;

    public ResultSessionState State { get; private set; }

    public IReadOnlyList<ConversationTurn> Turns => _visibleTurns;

    public event EventHandler? Changed;

    public Task GenerateAsync(SkillDefinition skill, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ThrowIfClosed();
        _skillName = skill.Name;

        var prompt = PromptComposer.ComposeInitial(skill, Selection.Text, _translationTarget);
        if (prompt is null)
        {
            var request = BeginRequest(ResultSessionState.AwaitingQuestion, cancellationToken);
            if (request.Token.IsCancellationRequested)
            {
                State = ResultSessionState.Cancelled;
                OnChanged();
            }

            FinishRequest(request.Version);
            return Task.CompletedTask;
        }

        var userTurn = prompt.Messages.Last(message => message.Role == ChatRole.User);
        _turns.Add(userTurn);
        var currentRequest = BeginRequest(ResultSessionState.Streaming, cancellationToken);
        return StreamAsync(prompt.Messages, currentRequest.Version, currentRequest.Token);
    }

    public Task AskAsync(string question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ThrowIfClosed();
        var trimmedQuestion = question.Trim();
        if (trimmedQuestion.Length == 0)
        {
            return Task.CompletedTask;
        }

        var prompt = PromptComposer.ComposeFollowUp(
            Selection.Text,
            _turns.ToArray(),
            trimmedQuestion);
        _turns.Add(new ConversationTurn(ChatRole.User, trimmedQuestion));
        var currentRequest = BeginRequest(ResultSessionState.Streaming, cancellationToken);
        return StreamAsync(prompt.Messages, currentRequest.Version, currentRequest.Token);
    }

    public Task RegenerateAsync(CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        CancelAndInvalidateRequest();
        OutputText = string.Empty;
        State = ResultSessionState.Idle;
        OnChanged();
        return Task.CompletedTask;
    }

    public void ChangeProvider(Guid providerId)
    {
        ThrowIfClosed();
        ActiveProviderId = providerId;
        OnChanged();
    }

    public void Stop()
    {
        if (State == ResultSessionState.Streaming)
        {
            _requestCancellation?.Cancel();
        }
    }

    public Task CloseAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            return _closeTask ??= CloseCoreAsync(cancellationToken);
        }
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Provider failures are represented by session state and must not escape to the UI.")]
    private async Task StreamAsync(
        IReadOnlyList<ConversationTurn> messages,
        int version,
        CancellationToken cancellationToken)
    {
        var assistantTurnIndex = -1;
        try
        {
            var profileId = ActiveProviderId;
            var profile = ResolveProfile(profileId);
            var request = new ProviderRequest(profile.Model, messages);
            await foreach (var delta in _providerHub.StreamAsync(
                               profileId,
                               request,
                               cancellationToken))
            {
                if (version != _requestVersion)
                {
                    return;
                }

                OutputText += delta.Text;
                if (assistantTurnIndex < 0)
                {
                    assistantTurnIndex = _turns.Count;
                    _turns.Add(new ConversationTurn(ChatRole.Assistant, OutputText));
                }
                else
                {
                    _turns[assistantTurnIndex] = new ConversationTurn(
                        ChatRole.Assistant,
                        OutputText);
                }

                OnChanged();
            }

            if (version == _requestVersion)
            {
                State = ResultSessionState.Completed;
                OnChanged();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (version == _requestVersion)
            {
                State = ResultSessionState.Cancelled;
                OnChanged();
            }
        }
        catch (ProviderException exception)
            when (exception.Failure.Kind == ProviderFailureKind.Cancelled)
        {
            if (version == _requestVersion)
            {
                State = ResultSessionState.Cancelled;
                OnChanged();
            }
        }
        catch (Exception)
        {
            if (version == _requestVersion)
            {
                State = ResultSessionState.Failed;
                OnChanged();
            }
        }
        finally
        {
            FinishRequest(version);
        }
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "History persistence is best effort and must never prevent closing a window.")]
    private async Task CloseCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_turns.Any(turn => turn.Role is ChatRole.User or ChatRole.Assistant))
            {
                var providerDisplayName = _providerProfiles.TryGetValue(
                    ActiveProviderId,
                    out var profile)
                    ? profile.DisplayName
                    : string.Empty;
                var history = new HistorySession(
                    _historySessionId,
                    Selection.CapturedAt,
                    Selection.SourceProcessName,
                    _skillName,
                    providerDisplayName,
                    Selection.Text,
                    _turns.ToArray());
                await _historyRepository.AddAsync(history, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            Trace.TraceError(
                "History save failed: {0}",
                exception.GetType().FullName ?? exception.GetType().Name);
        }
        finally
        {
            CancelAndInvalidateRequest();
            _closed = true;
        }
    }

    private CurrentRequest BeginRequest(
        ResultSessionState initialState,
        CancellationToken cancellationToken)
    {
        CancelAndInvalidateRequest();
        _requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        OutputText = string.Empty;
        State = initialState;
        OnChanged();
        return new CurrentRequest(_requestVersion, _requestCancellation.Token);
    }

    private void CancelAndInvalidateRequest()
    {
        _requestVersion++;
        var cancellation = _requestCancellation;
        _requestCancellation = null;
        if (cancellation is not null)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
    }

    private void FinishRequest(int version)
    {
        if (version != _requestVersion)
        {
            return;
        }

        _requestCancellation?.Dispose();
        _requestCancellation = null;
    }

    private ProviderProfile ResolveProfile(Guid profileId) =>
        _providerProfiles.TryGetValue(profileId, out var profile)
            ? profile
            : throw new ProviderConfigurationException("The model profile is unavailable.");

    private void ThrowIfClosed()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
    }

    private void OnChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private readonly record struct CurrentRequest(int Version, CancellationToken Token);
}

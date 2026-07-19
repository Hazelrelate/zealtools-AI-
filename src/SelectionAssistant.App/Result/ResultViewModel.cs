using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Sessions;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Windows;

namespace SelectionAssistant.App.Result;

public sealed record ResultProviderOption(Guid Id, string DisplayName, string Model);

public sealed partial class ResultViewModel : ObservableObject
{
    private readonly IClipboardService _clipboard;
    private readonly SynchronizationContext? _synchronizationContext;
    private readonly ISourceWritebackService _writeback;
    private ResultProviderOption? _selectedProvider;
    private bool _closed;

    [ObservableProperty]
    private string _followUpQuestion = string.Empty;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isSelectionExpanded;

    [ObservableProperty]
    private string _operationStatus = string.Empty;

    public ResultViewModel(
        ResultSession session,
        string skillName,
        IReadOnlyList<ResultProviderOption> providers,
        IClipboardService clipboard,
        ISourceWritebackService writeback)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(skillName);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(writeback);

        Session = session;
        SkillName = skillName;
        Providers = providers;
        _clipboard = clipboard;
        _writeback = writeback;
        _synchronizationContext = SynchronizationContext.Current;
        _selectedProvider = Providers.FirstOrDefault(provider => provider.Id == session.ActiveProviderId);
        Session.Changed += OnSessionChanged;
    }

    public ResultSession Session { get; }

    public string SkillName { get; }

    public IReadOnlyList<ResultProviderOption> Providers { get; }

    public string SelectionText => Session.Selection.Text;

    public string OutputText => Session.OutputText;

    public ResultSessionState State => Session.State;

    public bool IsStreaming => State == ResultSessionState.Streaming;

    public bool HasOutput => OutputText.Length > 0;

    public string StateText => State switch
    {
        ResultSessionState.Idle => "等待生成",
        ResultSessionState.AwaitingQuestion => "等待提问",
        ResultSessionState.Streaming => "正在生成",
        ResultSessionState.Completed => "已完成",
        ResultSessionState.Cancelled => "已停止",
        ResultSessionState.Failed => "生成失败",
        _ => string.Empty,
    };

    public string ErrorText => State == ResultSessionState.Failed
        ? "生成失败，请检查模型配置或稍后重试。"
        : string.Empty;

    public ResultProviderOption? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (value is null || !SetProperty(ref _selectedProvider, value))
            {
                return;
            }

            Session.ChangeProvider(value.Id);
            OnPropertyChanged(nameof(CurrentModelTitle));
        }
    }

    public string CurrentModelTitle => _selectedProvider is null
        ? "未选择模型"
        : $"{_selectedProvider.DisplayName} · {_selectedProvider.Model}";

    public event EventHandler? CloseRequested;

    public Task GenerateAsync(
        SkillDefinition skill,
        CancellationToken cancellationToken = default) =>
        Session.GenerateAsync(skill, cancellationToken);

    public async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Session.Changed -= OnSessionChanged;
        await Session.CloseAsync(cancellationToken);
    }

    partial void OnFollowUpQuestionChanged(string value) =>
        SendFollowUpCommand.NotifyCanExecuteChanged();

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => Session.Stop();

    private bool CanStop() => IsStreaming;

    [RelayCommand(CanExecute = nameof(CanUseOutput))]
    private void Copy()
    {
        try
        {
            _clipboard.SetText(OutputText);
            OperationStatus = "已复制完整结果。";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            OperationStatus = "复制失败。";
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseOutput))]
    private async Task ReplaceAsync()
    {
        try
        {
            var result = await _writeback.ReplaceAsync(
                Session.Selection,
                OutputText,
                CancellationToken.None);
            OperationStatus = FormatWritebackStatus(result, "已替换来源选区。");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            OperationStatus = "无法安全写回来源窗口。";
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseOutput))]
    private async Task InsertAsync()
    {
        try
        {
            var result = await _writeback.InsertAsync(
                Session.Selection,
                OutputText,
                CancellationToken.None);
            OperationStatus = FormatWritebackStatus(result, "已插入来源位置。");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            OperationStatus = "无法安全写回来源窗口。";
        }
    }

    private bool CanUseOutput() => HasOutput;

    [RelayCommand]
    private Task RegenerateAsync() => Session.RegenerateAsync(CancellationToken.None);

    [RelayCommand(CanExecute = nameof(CanSendFollowUp))]
    private async Task SendFollowUpAsync()
    {
        var question = FollowUpQuestion.Trim();
        if (question.Length == 0)
        {
            return;
        }

        FollowUpQuestion = string.Empty;
        await Session.AskAsync(question, CancellationToken.None);
    }

    private bool CanSendFollowUp() =>
        !IsStreaming && !string.IsNullOrWhiteSpace(FollowUpQuestion);

    [RelayCommand]
    private void TogglePin() => IsPinned = !IsPinned;

    [RelayCommand]
    private void RequestClose() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (_synchronizationContext is not null &&
            !ReferenceEquals(SynchronizationContext.Current, _synchronizationContext))
        {
            _synchronizationContext.Post(_ => RefreshSessionProperties(), null);
            return;
        }

        RefreshSessionProperties();
    }

    private void RefreshSessionProperties()
    {
        var activeProvider = Providers.FirstOrDefault(
            provider => provider.Id == Session.ActiveProviderId);
        if (activeProvider is not null && !Equals(_selectedProvider, activeProvider))
        {
            _selectedProvider = activeProvider;
            OnPropertyChanged(nameof(SelectedProvider));
            OnPropertyChanged(nameof(CurrentModelTitle));
        }

        OnPropertyChanged(nameof(OutputText));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(HasOutput));
        StopCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
        ReplaceCommand.NotifyCanExecuteChanged();
        InsertCommand.NotifyCanExecuteChanged();
        SendFollowUpCommand.NotifyCanExecuteChanged();
    }

    private static string FormatWritebackStatus(WritebackResult result, string successMessage)
    {
        if (result.Succeeded)
        {
            return successMessage;
        }

        return result.FellBackToCopy
            ? "无法安全写回，结果已复制。"
            : "无法安全写回来源窗口。";
    }
}

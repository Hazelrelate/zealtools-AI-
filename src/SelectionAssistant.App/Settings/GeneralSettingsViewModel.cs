using CommunityToolkit.Mvvm.ComponentModel;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Triggering;
using System.Collections.ObjectModel;
using System.IO;

namespace SelectionAssistant.App.Settings;

public sealed class GeneralSettingsViewModel : ObservableObject
{
    private readonly SettingsState _state;
    private readonly ITriggerService _triggerService;
    private bool _enabled;
    private string _hotKey = string.Empty;
    private bool _startWithWindows;
    private bool _autoPopupEnabled;
    private string _translationTarget = string.Empty;
    private string? _errorMessage;

    internal GeneralSettingsViewModel(SettingsState state, ITriggerService triggerService)
    {
        _state = state;
        _triggerService = triggerService;
        AllowedProcesses = [];
        ApplyFields(state.Current);
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public string HotKey
    {
        get => _hotKey;
        set => SetProperty(ref _hotKey, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => SetProperty(ref _startWithWindows, value);
    }

    public bool AutoPopupEnabled
    {
        get => _autoPopupEnabled;
        set => SetProperty(ref _autoPopupEnabled, value);
    }

    public string TranslationTarget
    {
        get => _translationTarget;
        set => SetProperty(ref _translationTarget, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public ObservableCollection<string> AllowedProcesses { get; }

    public void AddAllowedProcess(string processName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        var normalized = NormalizeProcessName(processName);
        if (normalized.Length > 0 && !AllowedProcesses.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            AllowedProcesses.Add(normalized);
        }
    }

    public void RemoveAllowedProcess(string processName)
    {
        var existing = AllowedProcesses.FirstOrDefault(
            candidate => candidate.Equals(processName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            AllowedProcesses.Remove(existing);
        }
    }

    public async Task<bool> SaveAsync(CancellationToken cancellationToken = default)
    {
        var previous = _state.Current;
        try
        {
            _ = HotKeyGesture.Parse(HotKey);
        }
        catch (FormatException exception)
        {
            ErrorMessage = exception.Message;
            return false;
        }

        var candidate = previous with
        {
            Enabled = Enabled,
            HotKey = HotKey,
            StartWithWindows = StartWithWindows,
            AutoPopupEnabled = AutoPopupEnabled,
            AutoPopupProcesses = AllowedProcesses
                .Select(NormalizeProcessName)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            TranslationTarget = TranslationTarget.Trim(),
        };

        try
        {
            _triggerService.Reconfigure(candidate);
        }
        catch (HotKeyRegistrationException)
        {
            ApplyFields(previous);
            ErrorMessage = "快捷键已被其他程序占用，请更换";
            return false;
        }
        catch (Exception exception)
        {
            ApplyFields(previous);
            ErrorMessage = exception.Message;
            return false;
        }

        try
        {
            await _state.SaveAsync(candidate, cancellationToken);
            ErrorMessage = null;
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RollBackTrigger(previous);
            ApplyFields(previous);
            throw;
        }
        catch (Exception saveException)
        {
            try
            {
                RollBackTrigger(previous);
            }
            catch (Exception rollbackException)
            {
                throw new InvalidOperationException(
                    "保存设置失败，且无法恢复原触发配置",
                    new AggregateException(saveException, rollbackException));
            }

            ApplyFields(previous);
            ErrorMessage = "保存失败，已恢复原设置";
            return false;
        }
    }

    private void RollBackTrigger(AppSettings previous) => _triggerService.Reconfigure(previous);

    private void ApplyFields(AppSettings settings)
    {
        Enabled = settings.Enabled;
        HotKey = settings.HotKey;
        StartWithWindows = settings.StartWithWindows;
        AutoPopupEnabled = settings.AutoPopupEnabled;
        TranslationTarget = settings.TranslationTarget;
        AllowedProcesses.Clear();
        foreach (var process in settings.AutoPopupProcesses
                     .Select(NormalizeProcessName)
                     .Where(name => name.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            AllowedProcesses.Add(process);
        }
    }

    private static string NormalizeProcessName(string value) =>
        Path.GetFileNameWithoutExtension(value.Trim());
}

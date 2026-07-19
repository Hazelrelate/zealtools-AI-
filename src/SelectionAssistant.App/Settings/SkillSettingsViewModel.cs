using CommunityToolkit.Mvvm.ComponentModel;
using SelectionAssistant.Core.Skills;
using System.Collections.ObjectModel;

namespace SelectionAssistant.App.Settings;

public sealed record SkillEditorInput(string Name, string IconKey, string PromptTemplate);

public sealed record SkillItemViewModel(
    Guid Id,
    string Name,
    string IconKey,
    string PromptTemplate,
    bool IsEnabled,
    bool IsBuiltIn,
    int Order);

public sealed class SkillEditorViewModel : ObservableObject
{
    private string _name = string.Empty;
    private string _iconKey = string.Empty;
    private string _promptTemplate = string.Empty;
    private string? _nameError;
    private string? _iconError;
    private string? _promptError;
    private bool _canSave;

    public IReadOnlyList<string> IconKeys { get; } = IconCatalog.Keys.Order(StringComparer.Ordinal).ToArray();

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                Validate();
            }
        }
    }

    public string IconKey
    {
        get => _iconKey;
        set
        {
            if (SetProperty(ref _iconKey, value))
            {
                Validate();
            }
        }
    }

    public string PromptTemplate
    {
        get => _promptTemplate;
        set
        {
            if (SetProperty(ref _promptTemplate, value))
            {
                Validate();
            }
        }
    }

    public string? NameError
    {
        get => _nameError;
        private set => SetProperty(ref _nameError, value);
    }

    public string? IconError
    {
        get => _iconError;
        private set => SetProperty(ref _iconError, value);
    }

    public string? PromptError
    {
        get => _promptError;
        private set => SetProperty(ref _promptError, value);
    }

    public bool CanSave
    {
        get => _canSave;
        private set => SetProperty(ref _canSave, value);
    }

    public void Validate()
    {
        NameError = string.IsNullOrWhiteSpace(Name) || Name.Length > 20
            ? "名称必须为 1..20 个字符"
            : null;
        IconError = !IconCatalog.Keys.Contains(IconKey)
            ? "图标必须来自 IconCatalog.Keys"
            : null;
        PromptError = string.IsNullOrEmpty(PromptTemplate) || PromptTemplate.Length > 10_000
            ? "提示词必须为 1..10,000 个字符"
            : !PromptTemplate.Contains("{selection}", StringComparison.Ordinal)
                ? "提示词必须包含 {selection}"
                : null;
        CanSave = NameError is null && IconError is null && PromptError is null;
    }
}

public sealed class SkillSettingsViewModel : ObservableObject
{
    private readonly SettingsState _state;
    private readonly SkillRegistry _registry;
    private string? _errorMessage;
    private Task _pendingPersistence = Task.CompletedTask;

    internal SkillSettingsViewModel(SettingsState state, SkillRegistry registry)
    {
        _state = state;
        _registry = registry;
        Items = [];
        RefreshItems();
    }

    public ObservableCollection<SkillItemViewModel> Items { get; }

    public Task PendingPersistence
    {
        get => _pendingPersistence;
        private set => SetProperty(ref _pendingPersistence, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public void Move(SkillItemViewModel item, int targetIndex)
    {
        ArgumentNullException.ThrowIfNull(item);
        var snapshot = CaptureRegistry();
        var ids = Items.Select(skill => skill.Id).ToList();
        var currentIndex = ids.IndexOf(item.Id);
        if (currentIndex < 0)
        {
            throw new ArgumentException("技能不在当前列表中", nameof(item));
        }

        targetIndex = Math.Clamp(targetIndex, 0, ids.Count - 1);
        ids.RemoveAt(currentIndex);
        ids.Insert(targetIndex, item.Id);
        _registry.Reorder(ids);
        RefreshItems();
        PendingPersistence = PersistMoveWithRollbackAsync(snapshot);
    }

    public async Task<SkillDefinition> SaveCustomAsync(
        Guid? skillId,
        SkillEditorInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var snapshot = CaptureRegistry();
        SkillDefinition skill;
        if (skillId is null)
        {
            skill = SkillDefinition.Custom(input.Name, input.IconKey, input.PromptTemplate);
            _registry.Add(skill);
            _registry.Reorder(_registry.All.Select(candidate => candidate.Id).ToArray());
        }
        else
        {
            var existing = _registry.All.FirstOrDefault(candidate => candidate.Id == skillId.Value)
                ?? throw new SkillValidationException("技能不存在");
            if (existing.Origin != SkillOrigin.Custom)
            {
                throw new SkillValidationException("此操作只用于自定义技能");
            }

            skill = existing with
            {
                Name = input.Name.Trim(),
                IconKey = input.IconKey,
                PromptTemplate = input.PromptTemplate,
            };
            _registry.Update(skill);
        }

        try
        {
            await PersistRegistryAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestoreRegistry(snapshot);
            throw;
        }
        catch (Exception exception)
        {
            RestoreRegistry(snapshot);
            ErrorMessage = "技能保存失败，已恢复原设置";
            throw new InvalidOperationException(ErrorMessage, exception);
        }
        RefreshItems();
        ErrorMessage = null;
        return _registry.All.Single(candidate => candidate.Id == skill.Id);
    }

    public async Task<bool> DeleteAsync(
        Guid skillId,
        CancellationToken cancellationToken = default)
    {
        var skill = _registry.All.FirstOrDefault(candidate => candidate.Id == skillId);
        if (skill is null)
        {
            ErrorMessage = "技能不存在";
            return false;
        }

        if (skill.Origin == SkillOrigin.BuiltIn)
        {
            ErrorMessage = "内置技能不能删除";
            return false;
        }

        var snapshot = CaptureRegistry();
        _registry.Delete(skillId);
        try
        {
            await PersistRegistryAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestoreRegistry(snapshot);
            throw;
        }
        catch (Exception)
        {
            RestoreRegistry(snapshot);
            ErrorMessage = "技能保存失败，已恢复原设置";
            return false;
        }
        RefreshItems();
        ErrorMessage = null;
        return true;
    }

    public async Task SetEnabledAsync(
        Guid skillId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var skill = _registry.All.FirstOrDefault(candidate => candidate.Id == skillId)
            ?? throw new SkillValidationException("技能不存在");
        var snapshot = CaptureRegistry();
        _registry.Update(skill with { IsEnabled = enabled });
        try
        {
            await PersistRegistryAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestoreRegistry(snapshot);
            throw;
        }
        catch (Exception exception)
        {
            RestoreRegistry(snapshot);
            ErrorMessage = "技能保存失败，已恢复原设置";
            throw new InvalidOperationException(ErrorMessage, exception);
        }
        RefreshItems();
        ErrorMessage = null;
    }

    public async Task RestoreBuiltInAsync(
        Guid skillId,
        CancellationToken cancellationToken = default)
    {
        var snapshot = CaptureRegistry();
        _registry.RestoreBuiltIn(skillId);
        try
        {
            await PersistRegistryAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RestoreRegistry(snapshot);
            throw;
        }
        catch (Exception exception)
        {
            RestoreRegistry(snapshot);
            ErrorMessage = "技能保存失败，已恢复原设置";
            throw new InvalidOperationException(ErrorMessage, exception);
        }
        RefreshItems();
        ErrorMessage = null;
    }

    private async Task PersistMoveWithRollbackAsync(SkillDefinition[] snapshot)
    {
        try
        {
            await PersistRegistryAsync();
            ErrorMessage = null;
        }
        catch (Exception)
        {
            RestoreRegistry(snapshot);
            ErrorMessage = "技能保存失败，已恢复原设置";
        }
    }

    private async Task PersistRegistryAsync(CancellationToken cancellationToken = default)
    {
        await _state.SaveAsync(
            _state.Current with { Skills = _registry.All.ToArray() },
            cancellationToken);
    }

    private SkillDefinition[] CaptureRegistry() => _registry.All.ToArray();

    private void RestoreRegistry(IReadOnlyList<SkillDefinition> snapshot)
    {
        var snapshotIds = snapshot.Select(skill => skill.Id).ToHashSet();
        foreach (var custom in _registry.All
                     .Where(skill => skill.Origin == SkillOrigin.Custom && !snapshotIds.Contains(skill.Id))
                     .ToArray())
        {
            _registry.Delete(custom.Id);
        }

        foreach (var skill in snapshot)
        {
            if (_registry.All.Any(current => current.Id == skill.Id))
            {
                _registry.Update(skill);
            }
            else
            {
                _registry.Add(skill);
            }
        }

        _registry.Reorder(snapshot.Select(skill => skill.Id).ToArray());
        RefreshItems();
    }

    private void RefreshItems()
    {
        Items.Clear();
        foreach (var skill in _registry.All.OrderBy(skill => skill.Order))
        {
            Items.Add(new SkillItemViewModel(
                skill.Id,
                skill.Name,
                skill.IconKey,
                skill.PromptTemplate,
                skill.IsEnabled,
                skill.Origin == SkillOrigin.BuiltIn,
                skill.Order));
        }
    }
}

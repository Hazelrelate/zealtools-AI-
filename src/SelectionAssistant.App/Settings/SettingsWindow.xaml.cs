using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SelectionAssistant.App.Settings;

public partial class SettingsWindow : Window
{
    private Guid? _editingProviderId;
    private Guid? _editingSkillId;
    private System.Windows.Point _skillDragStart;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        ProviderKindInput.ItemsSource = Enum.GetValues<ProviderKind>();
        ProviderKindInput.SelectedItem = ProviderKind.OpenAi;
        SkillIconInput.ItemsSource = IconCatalog.Keys.Order(StringComparer.Ordinal).ToArray();
        Closed += (_, _) => ViewModel.History.Dispose();
    }

    public SettingsViewModel ViewModel { get; }

    public void SelectSkillsPage() => SettingsTabs.SelectedIndex = 2;

    public void SelectHistoryPage() => SettingsTabs.SelectedIndex = 3;

    private void OnAddAllowedProcess(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(AllowedProcessInput.Text))
        {
            ViewModel.General.AddAllowedProcess(AllowedProcessInput.Text);
            AllowedProcessInput.Clear();
        }
    }

    private void OnRemoveAllowedProcess(object sender, RoutedEventArgs e)
    {
        if (AllowedProcessList.SelectedItem is string process)
        {
            ViewModel.General.RemoveAllowedProcess(process);
        }
    }

    private async void OnSaveGeneral(object sender, RoutedEventArgs e) =>
        await RunUiActionAsync(() => ViewModel.General.SaveAsync());

    private void OnProviderSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProviderList.SelectedItem is not ProviderItemViewModel provider)
        {
            return;
        }

        _editingProviderId = provider.Id;
        ProviderName.Text = provider.DisplayName;
        ProviderKindInput.SelectedItem = provider.Kind;
        ProviderBaseUrl.Text = provider.BaseUrl;
        ProviderModel.Text = provider.Model;
        ProviderApiKey.Clear();
        ProviderEnabled.IsChecked = provider.IsEnabled;
        ReplaceCredential.IsChecked = false;
    }

    private void OnNewProvider(object sender, RoutedEventArgs e)
    {
        _editingProviderId = null;
        ProviderList.SelectedItem = null;
        ProviderName.Clear();
        ProviderKindInput.SelectedItem = ProviderKind.OpenAi;
        ProviderBaseUrl.Text = "https://api.openai.com/v1/";
        ProviderModel.Clear();
        ProviderApiKey.Clear();
        ProviderEnabled.IsChecked = true;
        ReplaceCredential.IsChecked = false;
    }

    private async void OnSaveProvider(object sender, RoutedEventArgs e) =>
        await RunUiActionAsync(() => ViewModel.Providers.SaveAsync(new ProviderEditorInput(
            ProviderName.Text,
            ProviderKindInput.SelectedItem is ProviderKind kind ? kind : ProviderKind.OpenAi,
            ProviderBaseUrl.Text,
            ProviderModel.Text,
            ProviderApiKey.Password,
            ProviderEnabled.IsChecked == true,
            _editingProviderId,
            ReplaceCredential.IsChecked == true)));

    private async void OnSetDefaultProvider(object sender, RoutedEventArgs e)
    {
        if (ProviderList.SelectedItem is ProviderItemViewModel provider)
        {
            await RunUiActionAsync(() => ViewModel.Providers.SetDefaultAsync(provider.Id));
        }
    }

    private async void OnTestProvider(object sender, RoutedEventArgs e)
    {
        if (ProviderList.SelectedItem is ProviderItemViewModel provider)
        {
            await RunUiActionAsync(() => ViewModel.Providers.TestConnectionAsync(provider.Id));
        }
    }

    private async void OnDeleteProvider(object sender, RoutedEventArgs e)
    {
        if (ProviderList.SelectedItem is ProviderItemViewModel provider)
        {
            await RunUiActionAsync(() => ViewModel.Providers.DeleteAsync(
                provider.Id));
        }
    }

    private async void OnDeleteProviderCredential(object sender, RoutedEventArgs e)
    {
        if (ProviderList.SelectedItem is ProviderItemViewModel provider)
        {
            await RunUiActionAsync(() => ViewModel.Providers.DeleteCredentialAsync(provider.Id));
        }
    }

    private async void OnDeleteAllCredentials(object sender, RoutedEventArgs e) =>
        await RunUiActionAsync(() => ViewModel.Providers.DeleteAllCredentialsAsync());

    private void OnSkillSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SkillList.SelectedItem is not SkillItemViewModel skill)
        {
            return;
        }

        var definition = ViewModel.Skills.Items.First(item => item.Id == skill.Id);
        _editingSkillId = definition.IsBuiltIn ? null : definition.Id;
        SkillNameInput.Text = definition.Name;
        SkillIconInput.SelectedItem = definition.IconKey;
        SkillPromptInput.Text = definition.PromptTemplate;
    }

    private void OnNewSkill(object sender, RoutedEventArgs e)
    {
        _editingSkillId = null;
        SkillList.SelectedItem = null;
        SkillNameInput.Clear();
        SkillIconInput.SelectedItem = IconCatalog.Keys.First();
        SkillPromptInput.Text = "请处理以下内容：\n{selection}";
        ShowSkillValidation(new SkillEditorViewModel
        {
            Name = SkillNameInput.Text,
            IconKey = SkillIconInput.SelectedItem?.ToString() ?? string.Empty,
            PromptTemplate = SkillPromptInput.Text,
        });
    }

    private async void OnSaveSkill(object sender, RoutedEventArgs e)
    {
        var editor = BuildSkillEditor();
        if (!editor.CanSave)
        {
            return;
        }

        await RunUiActionAsync(() => ViewModel.Skills.SaveCustomAsync(
            _editingSkillId,
            new SkillEditorInput(editor.Name, editor.IconKey, editor.PromptTemplate)));
    }

    private async void OnDeleteSkill(object sender, RoutedEventArgs e)
    {
        if (SkillList.SelectedItem is SkillItemViewModel skill)
        {
            await RunUiActionAsync(() => ViewModel.Skills.DeleteAsync(skill.Id));
        }
    }

    private async void OnRestoreSkill(object sender, RoutedEventArgs e)
    {
        if (SkillList.SelectedItem is SkillItemViewModel { IsBuiltIn: true } skill)
        {
            await RunUiActionAsync(() => ViewModel.Skills.RestoreBuiltInAsync(skill.Id));
        }
    }

    private async void OnToggleSkill(object sender, RoutedEventArgs e)
    {
        if (SkillList.SelectedItem is SkillItemViewModel skill)
        {
            await RunUiActionAsync(() => ViewModel.Skills.SetEnabledAsync(skill.Id, !skill.IsEnabled));
        }
    }

    private void OnMoveSkillUp(object sender, RoutedEventArgs e) => MoveSelectedSkill(-1);

    private void OnMoveSkillDown(object sender, RoutedEventArgs e) => MoveSelectedSkill(1);

    private void MoveSelectedSkill(int offset)
    {
        if (SkillList.SelectedItem is not SkillItemViewModel skill)
        {
            return;
        }

        var index = ViewModel.Skills.Items.IndexOf(skill);
        ViewModel.Skills.Move(skill, index + offset);
        _ = ObservePendingSkillSaveAsync();
    }

    private void OnSkillListMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed &&
            SkillList.SelectedItem is SkillItemViewModel skill &&
            (e.GetPosition(SkillList) - _skillDragStart).Length > 8)
        {
            _ = System.Windows.DragDrop.DoDragDrop(
                SkillList,
                skill,
                System.Windows.DragDropEffects.Move);
        }
    }

    private void OnSkillListMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        _skillDragStart = e.GetPosition(SkillList);

    private void OnSkillListDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(SkillItemViewModel)) ||
            e.Data.GetData(typeof(SkillItemViewModel)) is not SkillItemViewModel skill)
        {
            return;
        }

        var target = ItemsControl.ContainerFromElement(SkillList, e.OriginalSource as DependencyObject)
            as ListBoxItem;
        var targetIndex = target is null ? ViewModel.Skills.Items.Count - 1 : SkillList.ItemContainerGenerator.IndexFromContainer(target);
        ViewModel.Skills.Move(skill, targetIndex);
        _ = ObservePendingSkillSaveAsync();
    }

    private async Task ObservePendingSkillSaveAsync()
    {
        try
        {
            await ViewModel.Skills.PendingPersistence;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The ViewModel already restores the registry and exposes a fixed error.
        }
    }

    private async void OnHistorySearchChanged(object sender, TextChangedEventArgs e) =>
        await RunUiActionAsync(() => ViewModel.History.SetSearchQueryAsync(HistorySearch.Text));

    private async void OnReopenHistory(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistorySessionSummary summary)
        {
            await RunUiActionAsync(() => ViewModel.History.ReopenAsync(summary.Id));
        }
    }

    private async void OnDeleteHistory(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is HistorySessionSummary summary)
        {
            await RunUiActionAsync(() => ViewModel.History.DeleteAsync(summary.Id));
        }
    }

    private async void OnClearHistory(object sender, RoutedEventArgs e) =>
        await RunUiActionAsync(() => ViewModel.History.ClearAsync());

    private SkillEditorViewModel BuildSkillEditor()
    {
        var editor = new SkillEditorViewModel
        {
            Name = SkillNameInput.Text,
            IconKey = SkillIconInput.SelectedItem?.ToString() ?? string.Empty,
            PromptTemplate = SkillPromptInput.Text,
        };
        editor.Validate();
        ShowSkillValidation(editor);
        return editor;
    }

    private void ShowSkillValidation(SkillEditorViewModel editor)
    {
        SkillNameError.Text = editor.NameError ?? string.Empty;
        SkillIconError.Text = editor.IconError ?? string.Empty;
        SkillPromptError.Text = editor.PromptError ?? string.Empty;
    }

    private static async Task RunUiActionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // ViewModels expose sanitized operation errors where applicable.
        }
    }

    private static async Task RunUiActionAsync<T>(Func<Task<T>> action)
    {
        try
        {
            _ = await action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // ViewModels expose sanitized operation errors where applicable.
        }
    }
}

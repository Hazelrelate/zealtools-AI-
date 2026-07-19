using SelectionAssistant.App.Settings;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Selection;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Skills;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Triggering;
using System.Text.Json;

namespace SelectionAssistant.UiTests;

[TestClass]
public sealed class SettingsViewModelTests
{
    [TestMethod]
    public async Task General_SaveAppliesTriggerBeforePersistingSettings()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.General.HotKey = "Ctrl+Alt+F12";
        fixture.General.Enabled = false;
        fixture.General.StartWithWindows = true;
        fixture.General.AutoPopupEnabled = true;
        fixture.General.TranslationTarget = "ja";
        fixture.General.AddAllowedProcess(@"C:\Program Files\Word\WINWORD.EXE");

        var saved = await fixture.General.SaveAsync();

        Assert.IsTrue(saved);
        Assert.AreEqual("Ctrl+Alt+F12", fixture.Store.Current.HotKey);
        Assert.IsFalse(fixture.Store.Current.Enabled);
        Assert.IsTrue(fixture.Store.Current.StartWithWindows);
        Assert.IsTrue(fixture.Store.Current.AutoPopupEnabled);
        Assert.AreEqual("ja", fixture.Store.Current.TranslationTarget);
        string[] expectedProcesses = ["WINWORD"];
        string[] expectedEvents = ["trigger:Ctrl+Alt+F12", "save:Ctrl+Alt+F12"];
        CollectionAssert.AreEqual(expectedProcesses, fixture.Store.Current.AutoPopupProcesses.ToArray());
        CollectionAssert.AreEqual(expectedEvents, fixture.Events);
    }

    [TestMethod]
    public async Task General_HotKeyConflictKeepsOldCombinationAndDoesNotPersistCandidate()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.General.HotKey = "Ctrl+Alt+F12";
        fixture.Trigger.ConflictingHotKey = "Ctrl+Alt+F12";

        var saved = await fixture.General.SaveAsync();

        Assert.IsFalse(saved);
        Assert.AreEqual("Ctrl+Alt+Q", fixture.General.HotKey);
        Assert.AreEqual("Ctrl+Alt+Q", fixture.Store.Current.HotKey);
        Assert.AreEqual("快捷键已被其他程序占用，请更换", fixture.General.ErrorMessage);
        Assert.AreEqual(0, fixture.Store.SaveCalls);
    }

    [TestMethod]
    public async Task General_PersistenceFailureRollsActiveTriggerBackToPreviousSettings()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.General.HotKey = "Ctrl+Alt+F12";
        fixture.Store.ThrowOnNextSave = true;

        var saved = await fixture.General.SaveAsync();

        Assert.IsFalse(saved);
        Assert.AreEqual("Ctrl+Alt+Q", fixture.General.HotKey);
        Assert.AreEqual("Ctrl+Alt+Q", fixture.Trigger.Applied[^1].HotKey);
        Assert.AreEqual("Ctrl+Alt+Q", fixture.Store.Current.HotKey);
        Assert.AreEqual("保存失败，已恢复原设置", fixture.General.ErrorMessage);
    }

    [TestMethod]
    public async Task Provider_SaveWritesSecretToVaultButNeverToSettingsJsonOrSecretReadback()
    {
        var fixture = await SettingsFixture.CreateAsync();

        var saved = await fixture.Providers.SaveAsync(new ProviderEditorInput(
            "我的 DeepSeek",
            ProviderKind.DeepSeek,
            "https://api.deepseek.com/",
            "deepseek-chat",
            "sk-fixture-secret",
            true));

        Assert.IsTrue(saved);
        Assert.AreEqual("sk-fixture-secret", fixture.Vault.LastWrittenSecret);
        Assert.IsFalse(fixture.Store.LastSavedJson.Contains("sk-fixture-secret", StringComparison.Ordinal));
        Assert.AreEqual(0, fixture.Vault.ReadCalls);
        Assert.AreEqual("••••••••", fixture.Providers.Items.Single().CredentialDisplay);
    }

    [TestMethod]
    public async Task Provider_EditEmptyOrUnconfirmedSecretRetainsExistingCredential()
    {
        var profile = Provider("existing");
        var fixture = await SettingsFixture.CreateAsync(Settings() with { ProviderProfiles = [profile] });

        await fixture.Providers.SaveAsync(new ProviderEditorInput(
            "renamed", profile.Kind, profile.BaseUri.AbsoluteUri, profile.Model, string.Empty, true, profile.Id));
        await fixture.Providers.SaveAsync(new ProviderEditorInput(
            "renamed again", profile.Kind, profile.BaseUri.AbsoluteUri, profile.Model, "ignored", true, profile.Id));

        Assert.AreEqual(0, fixture.Vault.WriteCalls);
        Assert.AreEqual(0, fixture.Vault.ReadCalls);
        Assert.AreEqual(profile.CredentialTarget, fixture.Store.Current.ProviderProfiles.Single().CredentialTarget);
    }

    [TestMethod]
    public async Task Provider_ExplicitReplaceAndDeleteCredentialUseVaultWithoutStoringSecret()
    {
        var profile = Provider("existing");
        var fixture = await SettingsFixture.CreateAsync(Settings() with { ProviderProfiles = [profile] });

        await fixture.Providers.SaveAsync(new ProviderEditorInput(
            profile.DisplayName,
            profile.Kind,
            profile.BaseUri.AbsoluteUri,
            profile.Model,
            "replacement-secret",
            true,
            profile.Id,
            ReplaceCredential: true));
        await fixture.Providers.DeleteCredentialAsync(profile.Id);

        Assert.AreEqual("replacement-secret", fixture.Vault.LastWrittenSecret);
        Assert.AreEqual(profile.CredentialTarget, fixture.Vault.DeletedTargets.Single());
        Assert.IsFalse(fixture.Store.LastSavedJson.Contains("replacement-secret", StringComparison.Ordinal));
        Assert.AreEqual(string.Empty, fixture.Providers.Items.Single().CredentialDisplay);
    }

    [TestMethod]
    public async Task Provider_RejectsNonLoopbackHttpBaseUrlBeforePersistence()
    {
        var fixture = await SettingsFixture.CreateAsync();

        var saved = await fixture.Providers.SaveAsync(new ProviderEditorInput(
            "unsafe", ProviderKind.OpenAiCompatible, "http://example.com/v1/", "model", "secret", true));

        Assert.IsFalse(saved);
        Assert.AreEqual("非本机模型地址必须使用 HTTPS", fixture.Providers.ErrorMessage);
        Assert.AreEqual(0, fixture.Store.SaveCalls);
        Assert.AreEqual(0, fixture.Vault.WriteCalls);
    }

    [TestMethod]
    public async Task Provider_DefaultCannotBeDeletedWithoutReplacementOrExplicitNoDefault()
    {
        var first = Provider("first");
        var second = Provider("second");
        var fixture = await SettingsFixture.CreateAsync(Settings() with
        {
            ProviderProfiles = [first, second],
            DefaultProviderId = first.Id,
        });

        var refused = await fixture.Providers.DeleteAsync(first.Id);
        var replaced = await fixture.Providers.DeleteAsync(first.Id, second.Id);

        Assert.IsFalse(refused);
        Assert.IsTrue(replaced);
        Assert.AreEqual(second.Id, fixture.Store.Current.DefaultProviderId);
        Assert.IsFalse(fixture.Store.Current.ProviderProfiles.Any(x => x.Id == first.Id));
    }

    [TestMethod]
    public async Task Provider_DeleteAllCredentialsRequiresConfirmationAndDoesNotClearOtherData()
    {
        var profile = Provider("existing");
        var fixture = await SettingsFixture.CreateAsync(Settings() with { ProviderProfiles = [profile] });
        fixture.Confirmation.Result = false;

        Assert.IsFalse(await fixture.Providers.DeleteAllCredentialsAsync());
        fixture.Confirmation.Result = true;
        Assert.IsTrue(await fixture.Providers.DeleteAllCredentialsAsync());

        Assert.AreEqual(1, fixture.Vault.DeleteAllCalls);
        Assert.HasCount(1, fixture.Store.Current.ProviderProfiles);
        Assert.AreEqual(0, fixture.History.ClearCalls);
    }

    [TestMethod]
    public async Task Provider_TestConnectionExposesSanitizedResult()
    {
        var profile = Provider("existing");
        var fixture = await SettingsFixture.CreateAsync(Settings() with { ProviderProfiles = [profile] });
        fixture.Hub.Result = new ConnectionTestResult(
            false,
            new ProviderFailure(ProviderFailureKind.Authentication, "身份验证失败", 401));

        var result = await fixture.Providers.TestConnectionAsync(profile.Id);

        Assert.AreEqual(fixture.Hub.Result, result);
        Assert.AreEqual("身份验证失败", fixture.Providers.ConnectionMessage);
    }

    [TestMethod]
    public async Task Skills_MoveChangesRegistryImmediatelyAndPersistsFullOrder()
    {
        var fixture = await SettingsFixture.CreateAsync();
        var rebut = fixture.Skills.Items.Single(x => x.Name == "反驳");

        fixture.Skills.Move(rebut, 0);
        await fixture.Skills.PendingPersistence;

        Assert.AreEqual("反驳", fixture.Registry.ToolbarSkills[0].Name);
        Assert.AreEqual(BuiltInSkillIds.Rebut, fixture.Store.Current.Skills[0].Id);
        Assert.HasCount(fixture.Registry.All.Count, fixture.Store.Current.Skills);
    }

    [TestMethod]
    public void SkillEditor_ReportsFixedFieldErrorsAndOnlyEnablesValidInput()
    {
        var editor = new SkillEditorViewModel
        {
            Name = new string('名', 21),
            IconKey = "Unknown",
            PromptTemplate = "missing token",
        };

        editor.Validate();

        Assert.IsFalse(editor.CanSave);
        Assert.AreEqual("名称必须为 1..20 个字符", editor.NameError);
        Assert.AreEqual("图标必须来自 IconCatalog.Keys", editor.IconError);
        Assert.AreEqual("提示词必须包含 {selection}", editor.PromptError);
        CollectionAssert.Contains(editor.IconKeys.ToArray(), "Edit");

        editor.Name = "改写";
        editor.IconKey = "Edit";
        editor.PromptTemplate = "请改写 {selection}";
        editor.Validate();
        Assert.IsTrue(editor.CanSave);
    }

    [TestMethod]
    public async Task Skills_CustomCrudPersistsAndBuiltInDeleteIsRefused()
    {
        var fixture = await SettingsFixture.CreateAsync();
        var custom = await fixture.Skills.SaveCustomAsync(
            null,
            new SkillEditorInput("改写", "Edit", "请改写 {selection}"));
        var updated = await fixture.Skills.SaveCustomAsync(
            custom.Id,
            new SkillEditorInput("改写 2", "Search", "重新处理 {selection}"));

        Assert.AreEqual("改写 2", updated.Name);
        Assert.IsFalse(await fixture.Skills.DeleteAsync(BuiltInSkillIds.Explain));
        Assert.IsTrue(await fixture.Skills.DeleteAsync(custom.Id));
        Assert.IsFalse(fixture.Registry.All.Any(x => x.Id == custom.Id));
        Assert.IsFalse(fixture.Store.Current.Skills.Any(x => x.Id == custom.Id));
    }

    [TestMethod]
    public async Task Skills_ToggleAndRestoreBuiltInPersistRegistryState()
    {
        var fixture = await SettingsFixture.CreateAsync();

        await fixture.Skills.SetEnabledAsync(BuiltInSkillIds.Explain, false);
        await fixture.Skills.RestoreBuiltInAsync(BuiltInSkillIds.Explain);

        Assert.IsTrue(fixture.Registry.All.Single(x => x.Id == BuiltInSkillIds.Explain).IsEnabled);
        Assert.IsTrue(fixture.Store.Current.Skills.Single(x => x.Id == BuiltInSkillIds.Explain).IsEnabled);
    }

    [TestMethod]
    public async Task Skills_MovePersistenceFailureRollsRegistryBackAndPendingTaskDoesNotFault()
    {
        var fixture = await SettingsFixture.CreateAsync();
        var rebut = fixture.Skills.Items.Single(x => x.Name == "反驳");
        fixture.Store.ThrowOnNextSave = true;

        fixture.Skills.Move(rebut, 0);
        await fixture.Skills.PendingPersistence;

        Assert.AreEqual(BuiltInSkillIds.Explain, fixture.Registry.All[0].Id);
        Assert.AreEqual(BuiltInSkillIds.Explain, fixture.Store.Current.Skills[0].Id);
        Assert.AreEqual("技能保存失败，已恢复原设置", fixture.Skills.ErrorMessage);
    }

    [TestMethod]
    public async Task Skills_CustomAddAndDeletePersistenceFailuresRestoreRegistry()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.Store.ThrowOnNextSave = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Skills.SaveCustomAsync(
            null,
            new SkillEditorInput("改写", "Edit", "请改写 {selection}")));
        Assert.IsFalse(fixture.Registry.All.Any(x => x.Name == "改写"));

        var custom = await fixture.Skills.SaveCustomAsync(
            null,
            new SkillEditorInput("改写", "Edit", "请改写 {selection}"));
        fixture.Store.ThrowOnNextSave = true;
        Assert.IsFalse(await fixture.Skills.DeleteAsync(custom.Id));
        Assert.IsTrue(fixture.Registry.All.Any(x => x.Id == custom.Id));
        Assert.IsTrue(fixture.Store.Current.Skills.Any(x => x.Id == custom.Id));
    }

    [TestMethod]
    public async Task Skills_ToggleAndRestorePersistenceFailuresRestorePreviousSkillState()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.Store.ThrowOnNextSave = true;

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Skills.SetEnabledAsync(BuiltInSkillIds.Explain, false));
        Assert.IsTrue(fixture.Registry.All.Single(x => x.Id == BuiltInSkillIds.Explain).IsEnabled);

        await fixture.Skills.SetEnabledAsync(BuiltInSkillIds.Explain, false);
        fixture.Store.ThrowOnNextSave = true;
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Skills.RestoreBuiltInAsync(BuiltInSkillIds.Explain));
        Assert.IsFalse(fixture.Registry.All.Single(x => x.Id == BuiltInSkillIds.Explain).IsEnabled);
        Assert.IsFalse(fixture.Store.Current.Skills.Single(x => x.Id == BuiltInSkillIds.Explain).IsEnabled);
    }

    [TestMethod]
    public async Task History_SearchDebouncesTwoHundredMillisecondsAndLimitsPreview()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.History.ItemsSource =
        [
            Summary("match", new string('字', 100)),
        ];

        await fixture.HistoryView.SetSearchQueryAsync("match");

        CollectionAssert.AreEqual(new[] { TimeSpan.FromMilliseconds(200) }, fixture.Delay.Delays);
        Assert.AreEqual("match", fixture.History.SearchQueries.Single());
        Assert.AreEqual(80, fixture.HistoryView.Items.Single().SelectionPreview.Length);
    }

    [TestMethod]
    public async Task History_DeleteRefreshesRowsAndReopenUsesFullSession()
    {
        var fixture = await SettingsFixture.CreateAsync();
        var summary = Summary("entry", "preview");
        var session = Session(summary.Id);
        fixture.History.ItemsSource = [summary];
        fixture.History.Session = session;
        await fixture.HistoryView.RefreshAsync();

        await fixture.HistoryView.ReopenAsync(summary.Id);
        await fixture.HistoryView.DeleteAsync(summary.Id);

        Assert.AreEqual(session, fixture.Opener.Opened);
        Assert.AreEqual(summary.Id, fixture.History.DeletedIds.Single());
        Assert.IsEmpty(fixture.HistoryView.Items);
    }

    [TestMethod]
    public async Task History_ClearRemovesRowsOnlyAfterConfirmation()
    {
        var fixture = await SettingsFixture.CreateAsync();
        fixture.History.ItemsSource = [Summary("entry", "preview")];
        await fixture.HistoryView.RefreshAsync();
        fixture.Confirmation.Result = false;

        Assert.IsFalse(await fixture.HistoryView.ClearAsync());
        Assert.HasCount(1, fixture.HistoryView.Items);
        Assert.AreEqual(0, fixture.History.ClearCalls);

        fixture.Confirmation.Result = true;
        Assert.IsTrue(await fixture.HistoryView.ClearAsync());
        Assert.AreEqual(1, fixture.History.ClearCalls);
        Assert.IsEmpty(fixture.HistoryView.Items);
    }

    [TestMethod]
    public async Task History_RepositoryIgnoringCancellationCannotPublishStaleSearchResults()
    {
        var fixture = await SettingsFixture.CreateAsync();
        var first = new TaskCompletionSource<IReadOnlyList<HistorySessionSummary>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<IReadOnlyList<HistorySessionSummary>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.History.OnSearch = (query, _) => query == "first" ? first.Task : second.Task;

        var firstSearch = fixture.HistoryView.SetSearchQueryAsync("first");
        await WaitUntilAsync(() => fixture.History.SearchQueries.Contains("first"));
        var secondSearch = fixture.HistoryView.SetSearchQueryAsync("second");
        await WaitUntilAsync(() => fixture.History.SearchQueries.Contains("second"));
        second.SetResult([Summary("second", "new")]);
        await secondSearch;
        first.SetResult([Summary("first", "stale")]);
        await firstSearch;

        Assert.AreEqual("second", fixture.HistoryView.Items.Single().SkillName);
    }

    [TestMethod]
    public async Task Settings_LoadHydratesRegistryFromPersistedSkillOrderWithoutReadingSecrets()
    {
        var reordered = BuiltInSkills.All.Reverse().Select((x, index) => x with { Order = index }).ToArray();
        var fixture = await SettingsFixture.CreateAsync(Settings() with
        {
            Skills = reordered,
            ProviderProfiles = [Provider("stored")],
        });

        Assert.AreEqual(BuiltInSkillIds.FreeQuestion, fixture.Registry.All[0].Id);
        Assert.AreEqual("••••••••", fixture.Providers.Items.Single().CredentialDisplay);
        Assert.AreEqual(0, fixture.Vault.ReadCalls);
    }

    private static AppSettings Settings() => AppSettings.CreateDefault();

    private static ProviderProfile Provider(string name) => new(
        Guid.NewGuid(),
        name,
        ProviderKind.DeepSeek,
        new Uri("https://api.deepseek.com/"),
        "deepseek-chat",
        $"SelectionAssistant/Providers/{name}",
        true);

    private static HistorySessionSummary Summary(string skill, string preview) => new(
        Guid.NewGuid(),
        new DateTimeOffset(2026, 7, 19, 0, 0, 0, TimeSpan.Zero),
        "WINWORD",
        skill,
        "provider",
        preview);

    private static HistorySession Session(Guid id) => new(
        id,
        new DateTimeOffset(2026, 7, 19, 0, 0, 0, TimeSpan.Zero),
        "WINWORD",
        "skill",
        "provider",
        "selection",
        [new ConversationTurn(ChatRole.User, "content")]);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (!condition())
        {
            if (DateTime.UtcNow >= timeout)
            {
                Assert.Fail("等待异步测试条件超时。");
            }
            await Task.Delay(10);
        }
    }

    private sealed class SettingsFixture
    {
        private SettingsFixture(
            SettingsViewModel root,
            FakeSettingsStore store,
            FakeCredentialVault vault,
            FakeProviderHub hub,
            FakeHistoryRepository history,
            FakeTriggerService trigger,
            FakeConfirmationService confirmation,
            FakeHistoryOpener opener,
            FakeSettingsDelay delay,
            SkillRegistry registry,
            List<string> events)
        {
            Root = root;
            Store = store;
            Vault = vault;
            Hub = hub;
            History = history;
            Trigger = trigger;
            Confirmation = confirmation;
            Opener = opener;
            Delay = delay;
            Registry = registry;
            Events = events;
        }

        public SettingsViewModel Root { get; }
        public GeneralSettingsViewModel General => Root.General;
        public ProviderSettingsViewModel Providers => Root.Providers;
        public SkillSettingsViewModel Skills => Root.Skills;
        public HistoryViewModel HistoryView => Root.History;
        public FakeSettingsStore Store { get; }
        public FakeCredentialVault Vault { get; }
        public FakeProviderHub Hub { get; }
        public FakeHistoryRepository History { get; }
        public FakeTriggerService Trigger { get; }
        public FakeConfirmationService Confirmation { get; }
        public FakeHistoryOpener Opener { get; }
        public FakeSettingsDelay Delay { get; }
        public SkillRegistry Registry { get; }
        public List<string> Events { get; }

        public static async Task<SettingsFixture> CreateAsync(AppSettings? settings = null)
        {
            var events = new List<string>();
            var store = new FakeSettingsStore(settings ?? Settings(), events);
            var vault = new FakeCredentialVault();
            var hub = new FakeProviderHub();
            var history = new FakeHistoryRepository();
            var trigger = new FakeTriggerService(events);
            var confirmation = new FakeConfirmationService();
            var opener = new FakeHistoryOpener();
            var delay = new FakeSettingsDelay();
            var registry = SkillRegistry.CreateDefault();
            var root = await SettingsViewModel.LoadAsync(
                store,
                vault,
                hub,
                registry,
                history,
                trigger,
                confirmation,
                opener,
                delay,
                CancellationToken.None);
            return new SettingsFixture(
                root, store, vault, hub, history, trigger, confirmation, opener, delay, registry, events);
        }
    }

    private sealed class FakeSettingsStore(AppSettings settings, List<string> events) : ISettingsStore
    {
        public AppSettings Current { get; private set; } = settings;
        public int SaveCalls { get; private set; }
        public bool ThrowOnNextSave { get; set; }
        public string LastSavedJson { get; private set; } = string.Empty;
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
        public Task SaveAsync(AppSettings value, CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            events.Add($"save:{value.HotKey}");
            if (ThrowOnNextSave)
            {
                ThrowOnNextSave = false;
                throw new IOException("save failed");
            }
            Current = value;
            LastSavedJson = JsonSerializer.Serialize(value);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCredentialVault : ICredentialVault
    {
        public int ReadCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public int DeleteAllCalls { get; private set; }
        public string? LastWrittenSecret { get; private set; }
        public List<string> DeletedTargets { get; } = [];
        public Task WriteAsync(string target, string secret, CancellationToken cancellationToken = default)
        {
            WriteCalls++;
            LastWrittenSecret = secret;
            return Task.CompletedTask;
        }
        public Task<string?> ReadAsync(string target, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            return Task.FromResult<string?>("must never be read by settings");
        }
        public Task DeleteAsync(string target, CancellationToken cancellationToken = default)
        {
            DeletedTargets.Add(target);
            return Task.CompletedTask;
        }
        public Task DeleteAllAsync(CancellationToken cancellationToken = default)
        {
            DeleteAllCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProviderHub : IProviderHub
    {
        public ConnectionTestResult Result { get; set; } = new(true, null);
        public async IAsyncEnumerable<ProviderDelta> StreamAsync(
            Guid profileId,
            ProviderRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
        public Task<ConnectionTestResult> TestConnectionAsync(Guid profileId, CancellationToken cancellationToken) =>
            Task.FromResult(Result);
    }

    private sealed class FakeHistoryRepository : IHistoryRepository
    {
        public HistorySessionSummary[] ItemsSource { get; set; } = [];
        public HistorySession? Session { get; set; }
        public List<string> SearchQueries { get; } = [];
        public List<Guid> DeletedIds { get; } = [];
        public int ClearCalls { get; private set; }
        public Func<string, CancellationToken, Task<IReadOnlyList<HistorySessionSummary>>>? OnSearch { get; set; }
        public Task AddAsync(HistorySession session, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<HistorySessionSummary>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            SearchQueries.Add(query);
            return OnSearch?.Invoke(query, cancellationToken)
                ?? Task.FromResult<IReadOnlyList<HistorySessionSummary>>(ItemsSource);
        }
        public Task<HistorySession?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Session);
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            DeletedIds.Add(id);
            ItemsSource = ItemsSource.Where(x => x.Id != id).ToArray();
            return Task.CompletedTask;
        }
        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            ClearCalls++;
            ItemsSource = [];
            return Task.CompletedTask;
        }
        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ItemsSource.Length);
    }

    private sealed class FakeTriggerService(List<string> events) : ITriggerService
    {
        public event EventHandler<TriggerContext>? Triggered;
        public string? ConflictingHotKey { get; set; }
        public List<AppSettings> Applied { get; } = [];
        public void Start(AppSettings settings) { }
        public void Reconfigure(AppSettings settings)
        {
            events.Add($"trigger:{settings.HotKey}");
            if (settings.HotKey == ConflictingHotKey)
            {
                throw new HotKeyRegistrationException();
            }
            Applied.Add(settings);
        }
        public void Stop() { }
        public void Dispose() { }
        public void Raise(TriggerContext context) => Triggered?.Invoke(this, context);
    }

    private sealed class FakeConfirmationService : ISettingsConfirmationService
    {
        public bool Result { get; set; }
        public List<SettingsConfirmationKind> Requests { get; } = [];
        public Task<bool> ConfirmAsync(SettingsConfirmationKind kind, CancellationToken cancellationToken = default)
        {
            Requests.Add(kind);
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeHistoryOpener : IHistorySessionOpener
    {
        public HistorySession? Opened { get; private set; }
        public void Open(HistorySession session) => Opened = session;
    }

    private sealed class FakeSettingsDelay : ISettingsDelay
    {
        public List<TimeSpan> Delays { get; } = [];
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Delays.Add(delay);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}

using System.Runtime.CompilerServices;
using SelectionAssistant.Core.Prompting;
using SelectionAssistant.Core.Providers;
using SelectionAssistant.Core.Settings;
using SelectionAssistant.Core.Storage;
using SelectionAssistant.Infrastructure.Providers;

namespace SelectionAssistant.Infrastructure.Tests.Providers;

[TestClass]
public sealed class ProviderHubTests
{
    [TestMethod]
    public async Task MissingProfile_ThrowsClearConfigurationFailure()
    {
        var store = new MutableSettingsStore(Settings());
        var hub = new ProviderHub(store, [new RecordingChatProvider(ProviderKind.OpenAi)]);

        var error = await Assert.ThrowsExactlyAsync<ProviderConfigurationException>(async () =>
            await hub.StreamAsync(Guid.NewGuid(), Request(), CancellationToken.None).ToListAsync());

        Assert.AreEqual("未找到模型配置", error.Message);
        Assert.AreEqual(1, store.LoadCount);
        Assert.AreEqual(0, store.SaveCount);
    }

    [TestMethod]
    public async Task EmptyProfileId_DoesNotFallBackToDefaultProfile()
    {
        var profile = Profile(ProviderKind.OpenAi, enabled: true);
        var store = new MutableSettingsStore(Settings([profile], profile.Id));
        var hub = new ProviderHub(store, [new RecordingChatProvider(ProviderKind.OpenAi)]);

        var error = await Assert.ThrowsExactlyAsync<ProviderConfigurationException>(async () =>
            await hub.StreamAsync(Guid.Empty, Request(), CancellationToken.None).ToListAsync());

        Assert.AreEqual("未找到模型配置", error.Message);
    }

    [TestMethod]
    public async Task DisabledProfile_ThrowsBeforeCallingAdapter()
    {
        var profile = Profile(ProviderKind.Gemini, enabled: false);
        var adapter = new RecordingChatProvider(ProviderKind.Gemini);
        var hub = new ProviderHub(new MutableSettingsStore(Settings([profile])), [adapter]);

        var error = await Assert.ThrowsExactlyAsync<ProviderConfigurationException>(async () =>
            await hub.StreamAsync(profile.Id, Request(), CancellationToken.None).ToListAsync());

        Assert.AreEqual("模型配置已禁用", error.Message);
        Assert.AreEqual(0, adapter.StreamCount);
    }

    [TestMethod]
    public async Task EachInvocationReloadsSettingsAndUsesUpdatedProfileKind()
    {
        var id = Guid.NewGuid();
        var openAiProfile = Profile(ProviderKind.OpenAi, enabled: true, id);
        var geminiProfile = Profile(ProviderKind.Gemini, enabled: true, id);
        var store = new MutableSettingsStore(Settings([openAiProfile]));
        var openAi = new RecordingChatProvider(ProviderKind.OpenAi);
        var gemini = new RecordingChatProvider(ProviderKind.Gemini);
        var hub = new ProviderHub(store, [openAi, gemini]);

        var first = await hub.StreamAsync(id, Request(), CancellationToken.None).ToListAsync();
        store.Current = Settings([geminiProfile]);
        var second = await hub.StreamAsync(id, Request(), CancellationToken.None).ToListAsync();

        Assert.AreEqual("OpenAi", first.Single().Text);
        Assert.AreEqual("Gemini", second.Single().Text);
        Assert.AreEqual(2, store.LoadCount);
        Assert.AreEqual(1, openAi.StreamCount);
        Assert.AreEqual(1, gemini.StreamCount);
        Assert.AreEqual(0, store.SaveCount);
    }

    [TestMethod]
    public async Task DeepSeekAndCustomCompatibleKindsRouteToDistinctAdapters()
    {
        var deepSeekProfile = Profile(ProviderKind.DeepSeek, enabled: true);
        var compatibleProfile = Profile(ProviderKind.OpenAiCompatible, enabled: true);
        var deepSeek = new RecordingChatProvider(ProviderKind.DeepSeek);
        var compatible = new RecordingChatProvider(ProviderKind.OpenAiCompatible);
        var hub = new ProviderHub(
            new MutableSettingsStore(Settings([deepSeekProfile, compatibleProfile])),
            [deepSeek, compatible]);

        await hub.StreamAsync(deepSeekProfile.Id, Request(), CancellationToken.None).ToListAsync();
        await hub.StreamAsync(compatibleProfile.Id, Request(), CancellationToken.None).ToListAsync();

        Assert.AreEqual(1, deepSeek.StreamCount);
        Assert.AreEqual(1, compatible.StreamCount);
        Assert.AreSame(deepSeekProfile, deepSeek.LastProfile);
        Assert.AreSame(compatibleProfile, compatible.LastProfile);
    }

    [TestMethod]
    public async Task TestConnection_ReloadsAndRoutesWithoutSavingSettings()
    {
        var profile = Profile(ProviderKind.Ollama, enabled: true);
        var store = new MutableSettingsStore(Settings([profile]));
        var adapter = new RecordingChatProvider(ProviderKind.Ollama);
        var hub = new ProviderHub(store, [adapter]);

        var result = await hub.TestConnectionAsync(profile.Id, CancellationToken.None);

        Assert.IsTrue(result.Success);
        Assert.AreEqual(1, adapter.TestCount);
        Assert.AreEqual(1, store.LoadCount);
        Assert.AreEqual(0, store.SaveCount);
    }

    private static ProviderRequest Request() =>
        new("test-model", [new ConversationTurn(ChatRole.User, "hello")]);

    private static ProviderProfile Profile(
        ProviderKind kind,
        bool enabled,
        Guid? id = null) =>
        new(
            id ?? Guid.NewGuid(),
            kind.ToString(),
            kind,
            kind == ProviderKind.Ollama
                ? new Uri("http://localhost:11434/")
                : new Uri("https://example.test/v1/"),
            "test-model",
            kind == ProviderKind.Ollama ? string.Empty : "credential-target",
            enabled);

    private static AppSettings Settings(
        IReadOnlyList<ProviderProfile>? profiles = null,
        Guid? defaultProviderId = null) =>
        AppSettings.CreateDefault() with
        {
            ProviderProfiles = profiles ?? [],
            DefaultProviderId = defaultProviderId,
        };
}

internal sealed class MutableSettingsStore(AppSettings current) : ISettingsStore
{
    public AppSettings Current { get; set; } = current;

    public int LoadCount { get; private set; }

    public int SaveCount { get; private set; }

    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LoadCount++;
        return Task.FromResult(Current);
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SaveCount++;
        Current = settings;
        return Task.CompletedTask;
    }
}

internal sealed class RecordingChatProvider(ProviderKind kind) : IChatProvider
{
    public ProviderKind Kind { get; } = kind;

    public int StreamCount { get; private set; }

    public int TestCount { get; private set; }

    public ProviderProfile? LastProfile { get; private set; }

    public async IAsyncEnumerable<ProviderDelta> StreamAsync(
        ProviderProfile profile,
        ProviderRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        StreamCount++;
        LastProfile = profile;
        await Task.Yield();
        yield return new(Kind.ToString());
    }

    public Task<ConnectionTestResult> TestConnectionAsync(
        ProviderProfile profile,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TestCount++;
        LastProfile = profile;
        return Task.FromResult(new ConnectionTestResult(true, null));
    }
}

using SelectionAssistant.Infrastructure.Security;

namespace SelectionAssistant.Infrastructure.Tests.Security;

[TestClass]
[DoNotParallelize]
public sealed class WindowsCredentialVaultIntegrationTests
{
    private const string TestCredentialNamespace = "SelectionAssistant.Tests";

    [TestMethod]
    public async Task WriteReadDelete_RoundTripsAndCleanupLeavesNoCredential()
    {
        var target = $"{TestCredentialNamespace}/{Guid.NewGuid():N}";
        var vault = new WindowsCredentialVault(TestCredentialNamespace);

        try
        {
            await vault.WriteAsync(target, "test-secret-中文");
            Assert.AreEqual("test-secret-中文", await vault.ReadAsync(target));

            await vault.DeleteAsync(target);

            Assert.IsNull(await vault.ReadAsync(target));
        }
        finally
        {
            await vault.DeleteAsync(target);
            Assert.IsNull(await vault.ReadAsync(target), "Test credential cleanup failed.");
        }
    }

    [TestMethod]
    public async Task DeleteAll_DeletesConfiguredTestNamespaceCredential()
    {
        var target = $"{TestCredentialNamespace}/{Guid.NewGuid():N}";
        var vault = new WindowsCredentialVault(TestCredentialNamespace);

        try
        {
            await vault.WriteAsync(target, "delete-all-test-value");

            await vault.DeleteAllAsync();

            Assert.IsNull(await vault.ReadAsync(target));
        }
        finally
        {
            await vault.DeleteAsync(target);
            Assert.IsNull(await vault.ReadAsync(target), "Test credential cleanup failed.");
        }
    }

    [TestMethod]
    public async Task ProductionConstructor_AcceptsOnlyApplicationTargetPrefix()
    {
        var applicationTarget = $"SelectionAssistant/{Guid.NewGuid():N}";
        var outsideTarget = $"SelectionAssistant.Tests/{Guid.NewGuid():N}";
        var vault = new WindowsCredentialVault();

        Assert.IsNull(await vault.ReadAsync(applicationTarget));
        var error = Assert.ThrowsExactly<ArgumentException>(
            () => vault.ReadAsync(outsideTarget));
        Assert.DoesNotContain(outsideTarget, error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ProductionConstructor_IsTheOnlyPublicConstructor()
    {
        var constructors = typeof(WindowsCredentialVault).GetConstructors();

        Assert.HasCount(1, constructors);
        Assert.IsEmpty(constructors[0].GetParameters());
    }

    [TestMethod]
    public void TestConstructor_RejectsAnyOtherNamespaceWithoutEchoingInput()
    {
        var invalidNamespace = $"SelectionAssistant.Tests.{Guid.NewGuid():N}";

        var error = Assert.ThrowsExactly<ArgumentException>(
            () => new WindowsCredentialVault(invalidNamespace));

        Assert.DoesNotContain(invalidNamespace, error.Message, StringComparison.Ordinal);
    }

    [TestMethod]
    public async Task WriteOutsideNamespace_IsRejectedWithoutEchoingTargetOrSecret()
    {
        var outsideTarget = $"SelectionAssistant/{Guid.NewGuid():N}";
        const string secret = "must-not-appear-in-error";
        var vault = new WindowsCredentialVault(TestCredentialNamespace);
        var cleanupVault = new WindowsCredentialVault();

        try
        {
            var error = Assert.ThrowsExactly<ArgumentException>(
                () => vault.WriteAsync(outsideTarget, secret));

            Assert.DoesNotContain(outsideTarget, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            await cleanupVault.DeleteAsync(outsideTarget);
            Assert.IsNull(
                await cleanupVault.ReadAsync(outsideTarget),
                "Out-of-namespace test credential cleanup failed.");
        }
    }
}

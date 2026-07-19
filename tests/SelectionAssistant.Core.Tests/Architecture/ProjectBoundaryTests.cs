namespace SelectionAssistant.Core.Tests.Architecture;

[TestClass]
public sealed class ProjectBoundaryTests
{
    [TestMethod]
    public void CoreAssembly_DoesNotReferenceUiOrInfrastructure()
    {
        var references = typeof(SelectionAssistant.Core.AssemblyMarker)
            .Assembly.GetReferencedAssemblies().Select(x => x.Name).ToArray();

        CollectionAssert.DoesNotContain(references, "PresentationFramework");
        CollectionAssert.DoesNotContain(references, "System.Windows.Forms");
        CollectionAssert.DoesNotContain(references, "Microsoft.Data.Sqlite");
        CollectionAssert.DoesNotContain(references, "SelectionAssistant.Infrastructure");
    }
}

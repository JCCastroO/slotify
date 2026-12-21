using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class CatalogApplicationTests
{
    [Fact]
    public void Catalog_application_does_not_depend_on_identity_or_infrastructure()
    {
        var application = Types.InAssembly(Modules.LoadAssembly("Catalog", "Application"));

        Assert.Contains(application.GetTypes(), type => type.Name == "RegisterBusiness");

        var result = application
            .ShouldNot().HaveDependencyOnAny("Slotify.Identity", "Slotify.Catalog.Infrastructure")
            .GetResult();

        Assert.True(result.IsSuccessful, $"Slotify.Catalog.Application breaks a rule: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Catalog_application_references_no_identity_or_infrastructure_assembly()
    {
        var references = Modules.LoadAssembly("Catalog", "Application").GetReferencedAssemblies()
            .Select(reference => reference.Name!);

        Assert.DoesNotContain(references, name => name.StartsWith("Slotify.Identity", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name == "Slotify.Catalog.Infrastructure");
    }

    [Fact]
    public void Catalog_application_project_references_no_identity_or_infrastructure_project()
    {
        var references = SolutionFiles.ModuleProjectReferences()["Slotify.Catalog.Application"]
            .Select(ProjectReferenceRules.ProjectNameOf);

        Assert.DoesNotContain(references, name => name.StartsWith("Slotify.Identity", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name == "Slotify.Catalog.Infrastructure");
    }
}

using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class CatalogDomainTests
{
    [Fact]
    public void Catalog_domain_does_not_depend_on_identity_ef_core_or_asp_net_core()
    {
        var domain = Types.InAssembly(Modules.LoadAssembly("Catalog", "Domain"));

        Assert.Contains(domain.GetTypes(), type => type.Name == "Business");

        var result = domain
            .ShouldNot().HaveDependencyOnAny("Slotify.Identity", "Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, $"Slotify.Catalog.Domain breaks a rule: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Catalog_domain_references_no_identity_assembly()
    {
        var references = Modules.LoadAssembly("Catalog", "Domain").GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain(references, name => name!.StartsWith("Slotify.Identity", StringComparison.Ordinal));
    }

    [Fact]
    public void Catalog_domain_does_reference_operation_result()
    {
        Assert.Contains(PackageReferenceRules.OperationResult, SolutionFiles.SourcePackageReferences()["Slotify.Catalog.Domain"]);
    }
}

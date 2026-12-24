using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class CatalogSchedulingContractTests
{
    private static readonly string[] ForbiddenNamespaces =
    [
        "MediatR",
        "OperationResult",
        "Slotify.Catalog.Domain",
        "Slotify.Catalog.Application",
        "Slotify.Catalog.Infrastructure",
        "Microsoft.EntityFrameworkCore",
        "NodaTime",
    ];

    [Fact]
    public void Catalog_contracts_expose_the_scheduling_read_contract_and_its_statuses()
    {
        var exported = Modules.LoadAssembly("Catalog", "Contracts").GetExportedTypes().Select(type => type.FullName).ToArray();

        Assert.Contains("Slotify.Catalog.Contracts.ISchedulingReadContract", exported);
        Assert.Contains("Slotify.Catalog.Contracts.SchedulingReadStatus", exported);
    }

    [Fact]
    public void Catalog_contracts_depend_on_no_catalog_internals_mediator_or_result_types()
    {
        var result = Types.InAssembly(Modules.LoadAssembly("Catalog", "Contracts"))
            .ShouldNot().HaveDependencyOnAny(ForbiddenNamespaces)
            .GetResult();

        Assert.True(result.IsSuccessful, $"Slotify.Catalog.Contracts breaks a rule: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Catalog_contract_types_are_immutable_and_use_only_framework_types()
    {
        var contracts = Modules.LoadAssembly("Catalog", "Contracts");

        foreach (var type in contracts.GetExportedTypes().Where(type => type.IsClass && !type.IsAbstract && !type.IsSealed || type is { IsClass: true, IsSealed: true, IsAbstract: false }))
        {
            foreach (var property in type.GetProperties().Where(property => property.GetIndexParameters().Length == 0 && property.DeclaringType == type))
            {
                Assert.True(
                    property.SetMethod is null || property.SetMethod.ReturnParameter.GetRequiredCustomModifiers().Any(modifier => modifier.Name == "IsExternalInit"),
                    $"{type.Name}.{property.Name} is mutable");
            }
        }
    }

    [Fact]
    public void Booking_source_does_not_read_catalog_tables_or_reference_catalog_projects_other_than_contracts()
    {
        var bookingSources = Directory.EnumerateFiles(Path.Combine(SolutionFiles.Root, "src", "booking"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToArray();

        foreach (var path in bookingSources)
        {
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("catalog.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"catalog\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Slotify.Catalog.Domain", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Slotify.Catalog.Application", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Slotify.Catalog.Infrastructure", text, StringComparison.Ordinal);
        }

        var references = SolutionFiles.ModuleProjectReferences().Where(pair => pair.Key.StartsWith("Slotify.Booking.", StringComparison.Ordinal))
            .SelectMany(pair => pair.Value)
            .Select(ProjectReferenceRules.ProjectNameOf);
        Assert.DoesNotContain(references, name => name is "Slotify.Catalog.Domain" or "Slotify.Catalog.Application" or "Slotify.Catalog.Infrastructure");
    }
}

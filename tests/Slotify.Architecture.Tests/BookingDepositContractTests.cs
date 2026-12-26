using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class BookingDepositContractTests
{
    private static readonly string[] ForbiddenNamespaces =
    [
        "MediatR",
        "OperationResult",
        "Slotify.Booking.Domain",
        "Slotify.Booking.Application",
        "Slotify.Booking.Infrastructure",
        "Microsoft.EntityFrameworkCore",
    ];

    [Fact]
    public void Booking_contracts_expose_the_deposit_contract_and_its_results()
    {
        var exported = Modules.LoadAssembly("Booking", "Contracts").GetExportedTypes().Select(type => type.FullName).ToArray();

        Assert.Contains("Slotify.Booking.Contracts.IBookingDepositContract", exported);
        Assert.Contains("Slotify.Booking.Contracts.ConfirmPaidResult", exported);
        Assert.Contains("Slotify.Booking.Contracts.DepositInfoResult", exported);
    }

    [Fact]
    public void Booking_contracts_depend_on_no_booking_internals_mediator_or_result_types()
    {
        var result = Types.InAssembly(Modules.LoadAssembly("Booking", "Contracts"))
            .ShouldNot().HaveDependencyOnAny(ForbiddenNamespaces)
            .GetResult();

        Assert.True(result.IsSuccessful, $"Slotify.Booking.Contracts breaks a rule: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void The_deposit_contract_is_implemented_by_an_internal_class_in_booking_application()
    {
        var implementations = Modules.LoadAssembly("Booking", "Application").GetTypes()
            .Where(type => type.IsClass && type.GetInterfaces().Any(contract => contract.Name == "IBookingDepositContract"))
            .ToArray();

        var implementation = Assert.Single(implementations);
        Assert.False(implementation.IsPublic);
    }

    [Fact]
    public void Booking_contracts_and_payments_references_stay_inside_the_contract_boundary()
    {
        var references = SolutionFiles.ModuleProjectReferences();

        Assert.Empty(ContractsReferencesBeyondAbstractions(references["Slotify.Booking.Contracts"]));
        Assert.All(
            references.Where(pair => pair.Key.StartsWith("Slotify.Payments.", StringComparison.Ordinal)).SelectMany(pair => pair.Value).Select(ProjectReferenceRules.ProjectNameOf),
            name => Assert.False(name.StartsWith("Slotify.Booking.", StringComparison.Ordinal) && name != "Slotify.Booking.Contracts", name));
        Assert.Empty(SolutionFiles.SourcePackageReferences()["Slotify.Booking.Contracts"]);
    }

    [Fact]
    public void A_reference_to_the_abstractions_is_allowed_in_booking_contracts()
    {
        Assert.Empty(ContractsReferencesBeyondAbstractions([$@"..\..\{SharedProjects.Abstractions}.csproj"]));
    }

    [Theory]
    [InlineData(SharedProjects.EntityFramework)]
    [InlineData("Slotify.Booking.Domain")]
    [InlineData("Slotify.ServiceDefaults")]
    public void Any_other_reference_in_booking_contracts_is_reported(string target)
    {
        Assert.Equal(target, Assert.Single(ContractsReferencesBeyondAbstractions([$@"..\{target}\{target}.csproj"])));
    }

    private static string[] ContractsReferencesBeyondAbstractions(IEnumerable<string> references) =>
        [.. references.Select(ProjectReferenceRules.ProjectNameOf).Where(name => name != SharedProjects.Abstractions)];
}

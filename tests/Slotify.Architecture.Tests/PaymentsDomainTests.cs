using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class PaymentsDomainTests
{
    [Fact]
    public void Payments_domain_depends_on_no_other_module()
    {
        var domain = Types.InAssembly(Modules.LoadAssembly("Payments", "Domain"));

        Assert.Contains(domain.GetTypes(), type => type.Name == "Charge");

        var result = domain
            .ShouldNot().HaveDependencyOnAny("Slotify.Booking", "Slotify.Catalog", "Slotify.Identity", "Slotify.Notifications")
            .GetResult();

        Assert.True(result.IsSuccessful, $"Slotify.Payments.Domain breaks a rule: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Payments_domain_references_no_other_module_assembly()
    {
        var references = Modules.LoadAssembly("Payments", "Domain").GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain(references, name => name!.StartsWith("Slotify.", StringComparison.Ordinal));
    }
}

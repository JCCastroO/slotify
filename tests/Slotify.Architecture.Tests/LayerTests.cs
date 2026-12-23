using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class LayerTests
{
    public static TheoryData<string> ModuleNames() => Modules.ModuleNames();

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Domain_does_not_depend_on_application_or_infrastructure(string module)
    {
        var domain = Types.InAssembly(Modules.LoadAssembly(module, "Domain"));

        Assert.NotEmpty(domain.GetTypes());

        var result = domain
            .ShouldNot().HaveDependencyOnAny(
                Modules.ProjectName(module, "Application"),
                Modules.ProjectName(module, "Infrastructure"))
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(module, "Domain", result));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Application_does_not_depend_on_infrastructure(string module)
    {
        var application = Types.InAssembly(Modules.LoadAssembly(module, "Application"));

        Assert.NotEmpty(application.GetTypes());

        var result = application
            .ShouldNot().HaveDependencyOnAny(Modules.ProjectName(module, "Infrastructure"))
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(module, "Application", result));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Domain_and_contracts_do_not_depend_on_mediatr(string module)
    {
        foreach (var layer in new[] { "Domain", "Contracts" })
        {
            var types = Types.InAssembly(Modules.LoadAssembly(module, layer));

            Assert.NotEmpty(types.GetTypes());

            var result = types.ShouldNot().HaveDependencyOn("MediatR").GetResult();

            Assert.True(result.IsSuccessful, Describe(module, layer, result));
        }
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Domain_does_not_depend_on_ef_core_npgsql_or_asp_net_core(string module)
    {
        var domain = Types.InAssembly(Modules.LoadAssembly(module, "Domain"));

        Assert.NotEmpty(domain.GetTypes());

        var result = domain
            .ShouldNot().HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore")
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(module, "Domain", result));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Contracts_does_not_depend_on_its_own_domain_application_or_infrastructure(string module)
    {
        var contracts = Types.InAssembly(Modules.LoadAssembly(module, "Contracts"));

        Assert.NotEmpty(contracts.GetTypes());

        var result = contracts
            .ShouldNot().HaveDependencyOnAny(
                Modules.ProjectName(module, "Domain"),
                Modules.ProjectName(module, "Application"),
                Modules.ProjectName(module, "Infrastructure"))
            .GetResult();

        Assert.True(result.IsSuccessful, Describe(module, "Contracts", result));
    }

    private static string Describe(string module, string layer, TestResult result) =>
        $"{Modules.ProjectName(module, layer)} breaks a layer rule: {string.Join(", ", result.FailingTypeNames ?? [])}";
}

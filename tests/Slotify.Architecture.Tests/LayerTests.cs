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

    private static string Describe(string module, string layer, TestResult result) =>
        $"{Modules.ProjectName(module, layer)} breaks a layer rule: {string.Join(", ", result.FailingTypeNames ?? [])}";
}

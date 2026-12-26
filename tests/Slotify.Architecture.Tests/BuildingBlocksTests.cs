using System.Reflection;
using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class BuildingBlocksTests
{
    [Theory]
    [MemberData(nameof(SharedProjects.Names), MemberType = typeof(SharedProjects))]
    public void Shared_assemblies_depend_on_no_module(string project)
    {
        Assert.NotEmpty(Modules.Names);

        AssertNoDependency(Assembly.Load(project), [.. Modules.Names.Select(Modules.RootNamespace)]);
    }

    [Theory]
    [MemberData(nameof(Modules.ModuleNames), MemberType = typeof(Modules))]
    public void Domain_depends_on_nothing_in_the_building_blocks(string module)
    {
        AssertNoDependency(Modules.LoadAssembly(module, "Domain"), SharedProjects.RootNamespace);
    }

    [Theory]
    [MemberData(nameof(Modules.ModuleNames), MemberType = typeof(Modules))]
    public void Application_and_contracts_do_not_depend_on_the_ef_core_building_block(string module)
    {
        AssertNoDependency(Modules.LoadAssembly(module, "Application"), SharedProjects.EntityFramework);
        AssertNoDependency(Modules.LoadAssembly(module, "Contracts"), SharedProjects.EntityFramework);
    }

    private static void AssertNoDependency(Assembly assembly, params string[] forbidden)
    {
        var types = Types.InAssembly(assembly);

        Assert.NotEmpty(types.GetTypes());

        var result = types.ShouldNot().HaveDependencyOnAny(forbidden).GetResult();

        Assert.True(
            result.IsSuccessful,
            $"{assembly.GetName().Name} breaks a rule: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
}

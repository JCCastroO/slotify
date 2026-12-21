using NetArchTest.Rules;

namespace Slotify.Architecture.Tests;

public class ModuleBoundaryTests
{
    public static TheoryData<string, string> ModulePairs() => Modules.ModulePairs();

    [Theory]
    [MemberData(nameof(ModulePairs))]
    public void Module_depends_on_another_module_only_through_its_contracts(string from, string to)
    {
        var subjects = Types.InAssemblies(Modules.AssembliesOf(from));

        Assert.NotEmpty(subjects.GetTypes());

        var forbidden = Modules.AssembliesOf(to)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !Modules.IsCompilerGenerated(type) && !Modules.IsContractsNamespace(to, type.Namespace))
            .Select(type => type.Namespace is { Length: > 0 } ns && ns != Modules.RootNamespace(to) ? ns : type.FullName!)
            .Distinct()
            .ToArray();

        Assert.NotEmpty(forbidden);

        var result = subjects.ShouldNot().HaveDependencyOnAny(forbidden).GetResult();

        Assert.True(result.IsSuccessful, Describe(from, to, result));
    }

    private static string Describe(string from, string to, TestResult result) =>
        $"Slotify.{from} depends on internals of Slotify.{to}: {string.Join(", ", result.FailingTypeNames ?? [])}";
}

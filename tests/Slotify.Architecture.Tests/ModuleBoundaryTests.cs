using NetArchTest.Rules;
using System.Text.RegularExpressions;

namespace Slotify.Architecture.Tests;

public class ModuleBoundaryTests
{
    public static TheoryData<string, string> ModulePairs() => Modules.ModulePairs();

    [Theory]
    [MemberData(nameof(ModulePairs))]
    public void Module_depends_on_another_module_only_through_its_contracts(string from, string to)
    {
        var subjects = Types.InAssemblies(Modules.AssembliesOf(from))
            .That().ResideInNamespaceMatching(Modules.NamespaceRegex(from));

        Assert.NotEmpty(subjects.GetTypes());

        var forbidden = Modules.AssembliesOf(to)
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => Regex.IsMatch(type.Namespace ?? string.Empty, Modules.NamespaceRegex(to))
                && !Modules.IsContractsNamespace(to, type.Namespace))
            .Select(type => type.Namespace == Modules.RootNamespace(to) ? type.FullName! : type.Namespace!)
            .Distinct()
            .ToArray();

        Assert.NotEmpty(forbidden);

        var result = subjects.ShouldNot().HaveDependencyOnAny(forbidden).GetResult();

        Assert.True(result.IsSuccessful, Describe(from, to, result));
    }

    private static string Describe(string from, string to, TestResult result) =>
        $"Slotify.{from} depends on internals of Slotify.{to}: {string.Join(", ", result.FailingTypeNames ?? [])}";
}

using System.Reflection;

namespace Slotify.Architecture.Tests;

internal static class Modules
{
    public static readonly string[] Layers = ["Domain", "Application", "Infrastructure", "Contracts"];

    public static readonly string[] Names =
    [
        .. SolutionFiles.ModuleProjectReferences().Keys
            .Select(project => ProjectReferenceRules.ParseModuleProject(project)!.Value.Module)
            .Distinct()
            .Order(),
    ];

    public static TheoryData<string> ModuleNames()
    {
        var data = new TheoryData<string>();
        foreach (var module in Names)
        {
            data.Add(module);
        }

        return data;
    }

    public static TheoryData<string, string> ModulePairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var from in Names)
        {
            foreach (var to in Names.Where(other => other != from))
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    public static TheoryData<string, string> ModuleLayers()
    {
        var data = new TheoryData<string, string>();
        foreach (var module in Names)
        {
            foreach (var layer in Layers)
            {
                data.Add(module, layer);
            }
        }

        return data;
    }

    public static string ProjectName(string module, string layer) => $"Slotify.{module}.{layer}";

    public static Assembly LoadAssembly(string module, string layer)
    {
        var name = ProjectName(module, layer);
        try
        {
            return Assembly.Load(name);
        }
        catch (FileNotFoundException exception)
        {
            throw new InvalidOperationException(
                $"{name} cannot be loaded. Add a ProjectReference to it in Slotify.Architecture.Tests.csproj " +
                "(and create the missing layer projects if the module is incomplete).",
                exception);
        }
    }

    public static Assembly[] AssembliesOf(string module) =>
        [.. Layers.Select(layer => LoadAssembly(module, layer))];

    public static string RootNamespace(string module) => $"Slotify.{module}";

    public static string NamespaceRegex(string module) => $@"^Slotify\.{module}(\.|$)";

    public static bool IsInNamespace(string root, string? ns) =>
        ns is not null && (ns == root || ns.StartsWith(root + ".", StringComparison.Ordinal));

    public static bool IsContractsNamespace(string module, string? ns) =>
        IsInNamespace(ProjectName(module, "Contracts"), ns);

    public static bool IsCompilerGenerated(Type type) =>
        type.Name.StartsWith('<')
        || (type.DeclaringType is { } declaring && IsCompilerGenerated(declaring))
        || IsEmbeddedAttribute(type);

    private static bool IsEmbeddedAttribute(Type type) =>
        type.Namespace is "Microsoft.CodeAnalysis" or "System.Runtime.CompilerServices"
        && type.GetCustomAttributesData().Any(data => data.AttributeType.FullName == "Microsoft.CodeAnalysis.EmbeddedAttribute");
}

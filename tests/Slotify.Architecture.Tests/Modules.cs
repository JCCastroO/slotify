using System.Reflection;

namespace Slotify.Architecture.Tests;

internal static class Modules
{
    public static readonly string[] Names = ["Booking", "Catalog", "Identity", "Notifications", "Payments"];

    public static readonly string[] Layers = ["Domain", "Application", "Infrastructure", "Contracts"];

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

    public static string ProjectName(string module, string layer) => $"Slotify.{module}.{layer}";

    public static Assembly LoadAssembly(string module, string layer) =>
        Assembly.Load(ProjectName(module, layer));

    public static Assembly[] AssembliesOf(string module) =>
        [.. Layers.Select(layer => LoadAssembly(module, layer))];

    public static string RootNamespace(string module) => $"Slotify.{module}";

    public static string NamespaceRegex(string module) => $@"^Slotify\.{module}(\.|$)";

    public static bool IsContractsNamespace(string module, string? ns)
    {
        var contracts = ProjectName(module, "Contracts");
        return ns is not null && (ns == contracts || ns.StartsWith(contracts + ".", StringComparison.Ordinal));
    }
}

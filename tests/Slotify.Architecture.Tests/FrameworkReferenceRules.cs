namespace Slotify.Architecture.Tests;

internal static class FrameworkReferenceRules
{
    public const string AspNetCore = "Microsoft.AspNetCore.App";

    private static readonly string[] RestrictedLayers = ["Domain", "Contracts"];

    public static IReadOnlyList<string> AspNetCoreViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> frameworksByProject) =>
    [
        .. frameworksByProject
            .Where(entry => entry.Value.Contains(AspNetCore, StringComparer.OrdinalIgnoreCase))
            .Where(entry => ProjectReferenceRules.ParseModuleProject(entry.Key) is (_, var layer) && RestrictedLayers.Contains(layer))
            .Select(entry => $"{entry.Key}: module Domain and Contracts projects may not reference the {AspNetCore} framework"),
    ];
}

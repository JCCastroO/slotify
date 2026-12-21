namespace Slotify.Architecture.Tests;

internal static class PackageReferenceRules
{
    public const string OperationResult = "Divino.OperationResult";

    public const string MediatR = "MediatR";

    private const string Api = "Slotify.Api";

    private static readonly string[] AllowedLayers = ["Domain", "Application", "Contracts"];

    public static IReadOnlyList<string> OperationResultViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Value.Contains(OperationResult, StringComparer.OrdinalIgnoreCase))
            .Where(entry => ProjectReferenceRules.ParseModuleProject(entry.Key) is not (_, var layer) || !AllowedLayers.Contains(layer))
            .Select(entry => $"{entry.Key}: only module Domain, Application and Contracts projects may reference {OperationResult}"),
    ];

    public static IReadOnlyList<string> MediatRViolations(IReadOnlyDictionary<string, IReadOnlyCollection<string>> packagesByProject) =>
    [
        .. packagesByProject
            .Where(entry => entry.Value.Contains(MediatR, StringComparer.OrdinalIgnoreCase))
            .Where(entry => entry.Key != Api
                && (ProjectReferenceRules.ParseModuleProject(entry.Key) is not (_, var layer) || layer != "Application"))
            .Select(entry => $"{entry.Key}: only module Application projects and {Api} may reference {MediatR}"),
    ];
}

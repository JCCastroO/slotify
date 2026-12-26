namespace Slotify.Architecture.Tests;

internal static class SharedProjects
{
    public const string Abstractions = "Slotify.BuildingBlocks.Messaging";

    public const string EntityFramework = "Slotify.BuildingBlocks.Messaging.EntityFrameworkCore";

    public const string RootNamespace = "Slotify.BuildingBlocks";

    public static readonly string[] All = [Abstractions, EntityFramework];

    public static TheoryData<string> Names() => [.. All];
}

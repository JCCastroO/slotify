using Aspire.Hosting.Dotnet;

namespace Slotify.AppHost;

public static class SlotifyApplication
{
    public const string PostgresName = "postgres";
    public const string DatabaseName = "slotify";
    public const string ApiName = "api";
    public const string PostgresVolumeName = "slotify-postgres-data";

    public const string DefaultApiProjectPath = "../Slotify.Api/Slotify.Api.csproj";

    public static IResourceBuilder<DotnetProjectResource> AddSlotify(
        this IDistributedApplicationBuilder builder,
        string apiProjectPath = DefaultApiProjectPath)
    {
        var postgres = builder.AddPostgres(PostgresName)
            .WithDataVolume(PostgresVolumeName);

        var database = postgres.AddDatabase(DatabaseName);

        return builder.AddDotnetProject(ApiName, apiProjectPath)
            .WithReference(database)
            .WaitFor(database)
            .WithExternalHttpEndpoints()
            .WithHttpHealthCheck("/health")
            .WithUrlForEndpoint("https", url =>
            {
                url.Url = "/swagger";
                url.DisplayText = "Swagger UI";
            });
    }
}

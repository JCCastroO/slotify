using Aspire.Hosting.Dotnet;

namespace Slotify.AppHost;

public static class SlotifyApplication
{
    public const string PostgresName = "postgres";
    public const string DatabaseName = "slotify";
    public const string ApiName = "api";
    public const string PostgresVolumeName = "slotify-postgres-data";

    public const string JwtSigningKeyParameterName = "jwt-signing-key";
    public const string JwtSigningKeySetting = "Identity__Jwt__SigningKey";
    public const int JwtSigningKeyLength = 64;

    public const string PixWebhookSecretParameterName = "pix-webhook-secret";
    public const string PixWebhookSecretSetting = "Payments__Webhook__SigningSecret";

    public const string HealthEndpointName = "health";
    public const string HealthPortSetting = "Health__InternalPort";
    public const string ReadyPath = "/health/ready";

    public const string DefaultApiProjectPath = "../Slotify.Api/Slotify.Api.csproj";

    public static IResourceBuilder<DotnetProjectResource> AddSlotify(
        this IDistributedApplicationBuilder builder,
        string apiProjectPath = DefaultApiProjectPath)
    {
        var postgres = builder.AddPostgres(PostgresName)
            .WithDataVolume(PostgresVolumeName);

        var database = postgres.AddDatabase(DatabaseName);

        var jwtSigningKey = builder.AddParameter(
            JwtSigningKeyParameterName,
            new GenerateParameterDefault { MinLength = JwtSigningKeyLength, Special = false },
            secret: true,
            persist: true);

        var pixWebhookSecret = builder.AddParameter(PixWebhookSecretParameterName, secret: true);

        return builder.AddDotnetProject(ApiName, apiProjectPath)
            .WithEnvironment(JwtSigningKeySetting, jwtSigningKey)
            .WithEnvironment(PixWebhookSecretSetting, pixWebhookSecret)
            .WithReference(database)
            .WaitFor(database)
            .DisableForwardedHeaders()
            .WithExternalHttpEndpoints()
            .WithHttpEndpoint(name: HealthEndpointName, env: HealthPortSetting)
            .WithEndpoint(HealthEndpointName, endpoint => endpoint.IsExternal = false)
            .WithHttpHealthCheck(ReadyPath, endpointName: HealthEndpointName)
            .WithUrlForEndpoint("https", url =>
            {
                url.Url = "/swagger";
                url.DisplayText = "Swagger UI";
            });
    }
}

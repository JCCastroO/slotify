using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.Postgres;
using Slotify.AppHost;

namespace Slotify.Architecture.Tests;

public class AppHostResourceModelTests
{
    private static IDistributedApplicationBuilder CreateModel()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.AddSlotify(Path.Combine(SolutionFiles.Root, "src", "Slotify.Api", "Slotify.Api.csproj"));
        return builder;
    }

    [Fact]
    public void Model_has_a_postgres_server_with_the_slotify_database()
    {
        var model = CreateModel();

        var server = Assert.Single(model.Resources.OfType<PostgresServerResource>());
        var database = Assert.Single(model.Resources.OfType<PostgresDatabaseResource>());
        Assert.Equal("slotify", database.Name);
        Assert.Equal("slotify", database.DatabaseName);
        Assert.Same(server, database.Parent);
    }

    [Fact]
    public void Postgres_data_is_kept_in_a_named_volume()
    {
        var model = CreateModel();
        var server = Assert.Single(model.Resources.OfType<PostgresServerResource>());

        var volume = Assert.Single(
            server.Annotations.OfType<ContainerMountAnnotation>(),
            mount => mount.Type == ContainerMountType.Volume);

        Assert.Equal(SlotifyApplication.PostgresVolumeName, volume.Source);
    }

    [Fact]
    public void Postgres_password_is_a_secret_parameter()
    {
        var model = CreateModel();
        var server = Assert.Single(model.Resources.OfType<PostgresServerResource>());

        var password = server.PasswordParameter;

        Assert.NotNull(password);
        Assert.True(password.Secret);
    }

    [Fact]
    public void Api_references_the_slotify_database_and_waits_for_it()
    {
        var model = CreateModel();
        var api = Assert.Single(model.Resources.OfType<DotnetProjectResource>());
        var database = Assert.Single(model.Resources.OfType<PostgresDatabaseResource>());

        Assert.Equal("api", api.Name);
        Assert.Contains(
            api.Annotations.OfType<ResourceRelationshipAnnotation>(),
            relationship => relationship.Resource == database && relationship.Type == "Reference");
        var wait = Assert.Single(
            api.Annotations.OfType<WaitAnnotation>(),
            annotation => annotation.Resource == database);
        Assert.Equal(WaitType.WaitUntilHealthy, wait.WaitType);
    }

    [Fact]
    public void Jwt_signing_key_is_a_generated_secret_parameter()
    {
        var model = CreateModel();

        var parameter = Assert.Single(
            model.Resources.OfType<ParameterResource>(),
            resource => resource.Name == SlotifyApplication.JwtSigningKeyParameterName);

        Assert.True(parameter.Secret);
        var persisted = parameter.Default!;
        Assert.Equal("UserSecretsParameterDefault", persisted.GetType().Name);
        var inner = persisted.GetType()
            .GetField("<parameterDefault>P", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(persisted);
        var generated = Assert.IsType<GenerateParameterDefault>(inner);
        Assert.True(generated.MinLength >= 32);
    }

    [Fact]
    public async Task Api_receives_the_jwt_signing_key_parameter_as_its_setting()
    {
        var model = CreateModel();
        var api = Assert.Single(model.Resources.OfType<DotnetProjectResource>());
        var parameter = Assert.Single(
            model.Resources.OfType<ParameterResource>(),
            resource => resource.Name == SlotifyApplication.JwtSigningKeyParameterName);

        var environment = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run), environmentVariables: environment);
        foreach (var annotation in api.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        Assert.Same(parameter, environment[SlotifyApplication.JwtSigningKeySetting]);
    }

    [Fact]
    public void Pix_webhook_secret_is_a_secret_parameter_without_a_default_value()
    {
        var model = CreateModel();

        var parameter = Assert.Single(
            model.Resources.OfType<ParameterResource>(),
            resource => resource.Name == SlotifyApplication.PixWebhookSecretParameterName);

        Assert.Equal("pix-webhook-secret", parameter.Name);
        Assert.True(parameter.Secret);
        Assert.Null(parameter.Default);
    }

    [Fact]
    public async Task Missing_pix_webhook_secret_fails_with_a_message_that_names_the_configuration_key()
    {
        var builder = DistributedApplication.CreateBuilder();
        builder.Configuration["Parameters:pix-webhook-secret"] = null;
        builder.AddSlotify(Path.Combine(SolutionFiles.Root, "src", "Slotify.Api", "Slotify.Api.csproj"));
        var parameter = Assert.Single(
            builder.Resources.OfType<ParameterResource>(),
            resource => resource.Name == SlotifyApplication.PixWebhookSecretParameterName);

        var failure = await Assert.ThrowsAnyAsync<Exception>(
            async () => await parameter.GetValueAsync(CancellationToken.None));

        Assert.Contains("Parameters:pix-webhook-secret", failure.Message);
    }

    [Fact]
    public async Task Api_receives_the_pix_webhook_secret_parameter_as_its_setting()
    {
        var model = CreateModel();
        var api = Assert.Single(model.Resources.OfType<DotnetProjectResource>());
        var parameter = Assert.Single(
            model.Resources.OfType<ParameterResource>(),
            resource => resource.Name == SlotifyApplication.PixWebhookSecretParameterName);

        var environment = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run), environmentVariables: environment);
        foreach (var annotation in api.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        Assert.Equal("Payments__Webhook__SigningSecret", SlotifyApplication.PixWebhookSecretSetting);
        Assert.Same(parameter, environment[SlotifyApplication.PixWebhookSecretSetting]);
    }

    [Fact]
    public void Api_disables_the_automatic_forwarded_headers_mode()
    {
        var model = CreateModel();
        var api = Assert.Single(model.Resources.OfType<DotnetProjectResource>());

        Assert.Single(api.Annotations.OfType<DisableForwardedHeadersAnnotation>());
    }

    [Fact]
    public void Api_health_check_targets_the_internal_ready_route()
    {
        var model = CreateModel();
        var api = Assert.Single(model.Resources.OfType<DotnetProjectResource>());

        var health = Assert.Single(api.Annotations.OfType<HealthCheckAnnotation>());
        Assert.Contains(
            api.Annotations.OfType<EndpointAnnotation>(),
            endpoint => endpoint.Name == SlotifyApplication.HealthEndpointName && endpoint.UriScheme == "http" && !endpoint.IsExternal);
        Assert.Equal("api_health_/health/ready_200_check", health.Key);
    }

    [Fact]
    public void Redis_and_rabbitmq_are_not_part_of_the_model()
    {
        var model = CreateModel();

        Assert.DoesNotContain(model.Resources, resource => resource is ContainerResource
            && (resource.Name.Contains("redis", StringComparison.OrdinalIgnoreCase)
                || resource.Name.Contains("rabbit", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("Slotify.AppHost")]
    [InlineData("Slotify.Api")]
    public void Project_has_a_user_secrets_id(string project)
    {
        var path = Path.Combine(SolutionFiles.Root, "src", project, project + ".csproj");

        var id = System.Xml.Linq.XDocument.Load(path).Descendants("UserSecretsId").Single().Value;

        Assert.True(Guid.TryParse(id, out _));
    }
}

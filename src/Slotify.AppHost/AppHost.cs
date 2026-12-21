var builder = DistributedApplication.CreateBuilder(args);

builder.AddDotnetProject("api", "../Slotify.Api/Slotify.Api.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health");

builder.Build().Run();

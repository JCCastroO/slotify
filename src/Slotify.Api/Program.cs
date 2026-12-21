using Microsoft.OpenApi;
using Slotify.Api.Endpoints;
using Slotify.Api.Errors;
using Slotify.Booking.Infrastructure;
using Slotify.Catalog.Infrastructure;
using Slotify.Identity.Infrastructure;
using Slotify.Notifications.Infrastructure;
using Slotify.Payments.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddBookingModule();
builder.AddCatalogModule();
builder.AddPaymentsModule();
builder.AddNotificationsModule();
builder.AddIdentityModule();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options => options.SwaggerDoc("v1", new OpenApiInfo
{
    Title = "Slotify API",
    Version = "v1",
    Description = "Booking API for local businesses, with protection against double booking.",
}));
builder.Services.AddResultProblemDetails();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.Services.StartOpenTelemetry();
    await app.Services.MigrateBookingModuleAsync();
    await app.Services.MigrateCatalogModuleAsync();
    await app.Services.MigratePaymentsModuleAsync();
    await app.Services.MigrateNotificationsModuleAsync();
    await app.Services.MigrateIdentityModuleAsync();
}

app.UseExceptionHandler();

app.MapDefaultEndpoints();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Slotify API v1"));
}

app.UseHttpsRedirection();

app.MapBookingPing();

var summaries = new[]
{
    "Freezing", "Bracing", "Chilly", "Cool", "Mild", "Warm", "Balmy", "Hot", "Sweltering", "Scorching"
};

app.MapGet("/weatherforecast", () =>
{
    var forecast =  Enumerable.Range(1, 5).Select(index =>
        new WeatherForecast
        (
            DateOnly.FromDateTime(DateTime.Now.AddDays(index)),
            Random.Shared.Next(-20, 55),
            summaries[Random.Shared.Next(summaries.Length)]
        ))
        .ToArray();
    return forecast;
})
.WithName("GetWeatherForecast");

app.Run();

public partial class Program;

record WeatherForecast(DateOnly Date, int TemperatureC, string? Summary)
{
    public int TemperatureF => 32 + (int)(TemperatureC / 0.5556);
}

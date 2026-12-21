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

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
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

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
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

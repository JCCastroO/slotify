using Microsoft.OpenApi;
using Slotify.Api.Endpoints;
using Slotify.Api.Errors;
using Slotify.Api.Health;
using Slotify.Api.Networking;
using Slotify.Api.RateLimiting;
using Slotify.Booking.Infrastructure;
using Slotify.Catalog.Infrastructure;
using Slotify.Identity.Infrastructure;
using Slotify.Api.Security;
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
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Slotify API",
        Version = "v1",
        Description = "Booking API for local businesses, with protection against double booking.",
    });
    options.AddBearerSecurity();
    options.AddWorkingHoursExamples();
    options.AddSlotsExamples();
    options.AddIdempotencyKeyHeader();
    options.AddBookingStatusEnum();
    options.AddPixWebhookContract();
});
builder.Services.AddResultProblemDetails();
builder.Services.AddRolePolicies();
builder.Services.AddTrustedProxies();
builder.Services.AddReadinessChecks();
builder.ListenOnInternalHealthPort();
builder.Services.AddRequestLimits();

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddPaymentsDevPay();
}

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

app.UseTrustedProxies();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseInternalHealthPort();
app.MapHealthEndpoints();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Slotify API v1"));
}

app.UseWhen(
    context => !context.Request.Path.StartsWithSegments(Extensions.HealthPathPrefix),
    branch => branch.UseHttpsRedirection());

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();
app.UseRequestBodyLimit();

app.MapBookingPing();
app.MapBookingListSlots();
app.MapBookingCreate();
app.MapBookingGet();
app.MapBookingCancel();
app.MapBookingReschedule();
app.MapBookingList();
app.MapBookingListBusiness();
app.MapPaymentsDeposit();
app.MapPaymentsWebhook();
if (app.Environment.IsDevelopment())
{
    app.MapPaymentsDevPay();
}

app.MapIdentityRegister();
app.MapIdentitySignIn();
app.MapIdentityMe();
app.MapIdentityOwnRole();
app.MapCatalogRegisterBusiness();
app.MapCatalogGetBusiness();
app.MapCatalogAddService();
app.MapCatalogEditService();
app.MapCatalogServiceStatus();
app.MapCatalogAddProfessional();
app.MapCatalogEditProfessional();
app.MapCatalogProfessionalStatus();
app.MapCatalogReadServices();
app.MapCatalogOfferedServices();
app.MapCatalogReadProfessionals();
app.MapCatalogAssignService();
app.MapCatalogUnassignService();
app.MapCatalogSetWorkingHours();
app.MapCatalogGetWorkingHours();
app.MapCatalogAddDayOff();
app.MapCatalogListDaysOff();
app.MapCatalogRemoveDayOff();

app.Run();

public partial class Program;

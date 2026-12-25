using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Slotify.Api.Endpoints;

internal static class BookingStatusSchema
{
    public static readonly string[] Values = ["pending", "confirmed", "cancelled", "expired"];

    public static SwaggerGenOptions AddBookingStatusEnum(this SwaggerGenOptions options)
    {
        options.SchemaFilter<BookingStatusSchemaFilter>();
        return options;
    }

    private sealed class BookingStatusSchemaFilter : ISchemaFilter
    {
        public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
        {
            if (context.Type != typeof(BookingGetEndpoint.BookingResponse)
                && context.Type != typeof(BookingCreateEndpoint.CreateBookingResponse))
            {
                return;
            }

            if (schema.Properties is { } properties
                && properties.TryGetValue("status", out var status)
                && status is OpenApiSchema statusSchema)
            {
                statusSchema.Enum = [.. Values.Select(value => (JsonNode)JsonValue.Create(value)!)];
                statusSchema.Description = "pending waits for the deposit, confirmed holds the slot, cancelled and expired are final.";
            }
        }
    }
}

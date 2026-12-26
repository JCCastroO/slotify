using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.OpenApi;
using Slotify.Api.Errors;
using Slotify.Api.Networking;
using Slotify.Api.RateLimiting;
using Slotify.Payments.Application;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Slotify.Api.Endpoints;

internal static class PaymentsWebhookEndpoint
{
    public const string Route = "/v1/payments/webhooks/pix";

    private const string OperationId = "PaymentsPixWebhook";

    private const int MaxBodyBytes = 16 * 1024;

    private static readonly JsonSerializerOptions BodyOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static IEndpointRouteBuilder MapPaymentsWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, async (IPixWebhookVerifier verifier, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
            {
                var body = await RequestBodyLimit.ReadAsync(http.Request, MaxBodyBytes, cancellationToken);
                var verified = verifier.Verify(
                    http.Request.Headers[IPixWebhookVerifier.TimestampHeader],
                    http.Request.Headers[IPixWebhookVerifier.SignatureHeader],
                    body);
                if (!verified.IsSuccess)
                {
                    return verified.ToHttpResult(http);
                }

                return (await sender.Send(ToCommand(body), cancellationToken)).ToHttpResult(http);
            })
            .WithName(OperationId)
            .WithSummary("Receives the signed Pix payment event of the provider.")
            .WithDescription("Anonymous but signed. X-Timestamp is the Unix time in seconds and must be within 5 minutes of the server time, in the past or the future. X-Signature is the lower-case hex HMAC-SHA256, with the shared secret, of the timestamp text, a dot and the exact bytes of the body. The body is at most 16 KB and each client address may send 300 requests per minute by default. Returns 200 with an empty body for every event that was understood, including a repeated one, a wrong amount (the booking is not confirmed) and a late payment (refunded). Errors: 401 payments.unauthorized.invalid_signature for a missing, repeated, malformed, old or wrong header or signature, without saying which; 400 payments.validation.invalid_request for a signed body with a missing or invalid field; 404 payments.not_found.charge for an unknown txid; 413 bad_request for a body over 16 KB; 429 rate_limited with Retry-After.")
            .AllowAnonymous()
            .RequireRateLimiting(RequestLimits.PixWebhookPolicy)
            .WithMetadata(new RequestBodyLimit.Metadata(MaxBodyBytes), new SignedRequestMetadata())
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    // The body is not declared with Accepts: that would answer 415 before the signature is checked.
    public static SwaggerGenOptions AddPixWebhookContract(this SwaggerGenOptions options)
    {
        options.OperationFilter<PixWebhookContractFilter>();
        return options;
    }

    // An unreadable body still reaches the handler, which refuses and counts it.
    private static ProcessPixWebhook ToCommand(byte[] body)
    {
        WebhookBody? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<WebhookBody>(body, BodyOptions);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        return new ProcessPixWebhook(parsed?.EventId, parsed?.Txid, parsed?.AmountInCents, parsed?.PaidAt);
    }

    private sealed record WebhookBody(string? EventId, string? Txid, int? AmountInCents, string? PaidAt)
    {
        public override string ToString() => nameof(WebhookBody);
    }

    private sealed class PixWebhookContractFilter : IOperationFilter
    {
        public void Apply(OpenApiOperation operation, OperationFilterContext context)
        {
            if (!string.Equals(operation.OperationId, OperationId, StringComparison.Ordinal))
            {
                return;
            }

            operation.Parameters ??= [];
            operation.Parameters.Add(Header(
                IPixWebhookVerifier.TimestampHeader,
                "Unix time in seconds, within 5 minutes of the server time.",
                new OpenApiSchema { Type = JsonSchemaType.String, Pattern = "^[0-9]+$" }));
            operation.Parameters.Add(Header(
                IPixWebhookVerifier.SignatureHeader,
                "Lower-case hex HMAC-SHA256 of the timestamp, a dot and the raw body.",
                new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 64, MaxLength = 64, Pattern = "^[0-9a-f]{64}$" }));

            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, IOpenApiMediaType>
                {
                    ["application/json"] = new OpenApiMediaType { Schema = BodySchema(), Example = Example() },
                },
            };
        }

        private static OpenApiParameter Header(string name, string description, OpenApiSchema schema) => new()
        {
            Name = name,
            In = ParameterLocation.Header,
            Required = true,
            Description = description,
            Schema = schema,
        };

        private static OpenApiSchema BodySchema() => new()
        {
            Type = JsonSchemaType.Object,
            Required = new HashSet<string> { "eventId", "txid", "amountInCents", "paidAt" },
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["eventId"] = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = 100, Pattern = "^[\\x21-\\x7E]{1,100}$" },
                ["txid"] = new OpenApiSchema { Type = JsonSchemaType.String, MinLength = 1, MaxLength = 35, Pattern = "^[A-Za-z0-9]{1,35}$" },
                ["amountInCents"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32", Minimum = "1" },
                ["paidAt"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" },
            },
        };

        private static JsonNode Example() => JsonNode.Parse("""
            {
              "eventId": "evt-0001",
              "txid": "4f9c2a7b1d8e4c6a9b3f5e2d7c1a8b90",
              "amountInCents": 1500,
              "paidAt": "2027-01-15T12:00:00Z"
            }
            """)!;
    }
}

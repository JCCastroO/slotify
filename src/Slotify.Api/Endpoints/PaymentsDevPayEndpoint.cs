using System.Net.Http.Headers;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Slotify.Api.Errors;
using Slotify.Payments.Application;

namespace Slotify.Api.Endpoints;

internal static class PaymentsDevPayEndpoint
{
    private const string HttpClientName = "pix-dev-webhook";

    private const string ProblemContentType = "application/problem+json";

    public static IServiceCollection AddPaymentsDevPay(this IServiceCollection services)
    {
        services.AddPaymentsDevPix();

        // No retries: the caller must see the webhook's own answer.
#pragma warning disable EXTEXP0001
        services.AddHttpClient(HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
            })
            .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        return services;
    }

    public static IEndpointRouteBuilder MapPaymentsDevPay(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/payments/dev/pix/{txid}/pay", async (string txid, ISender sender, IHttpClientFactory clients, HttpContext http, CancellationToken cancellationToken) =>
            {
                var prepared = await sender.Send(new PrepareDevPixPayment(txid), cancellationToken);
                if (!prepared.TryGetValue(out var webhook))
                {
                    return prepared.ToHttpResult(http);
                }

                using var message = ToRequest(http.Request, webhook);
                using var client = clients.CreateClient(HttpClientName);
                using var response = await client.SendAsync(message, cancellationToken);
                return response.IsSuccessStatusCode
                    ? TypedResults.Ok(new DevPayResponse((int)response.StatusCode, webhook.EventId))
                    : await ForwardAsync(response, http, cancellationToken);
            })
            .WithName("PaymentsDevPay")
            .WithSummary("Simulates the payment of a charge, for demos.")
            .WithDescription("Exists only in the Development environment. Takes no body and no token. Builds a payment event for the charge of the txid (its full amount, paid now), signs it and posts it over HTTP to POST /v1/payments/webhooks/pix of this application, so the signature check and the webhook limits apply. Returns 200 with the status of the webhook and the eventId that was sent. Errors: 404 payments.not_found.charge for an unknown txid; any error of the webhook is returned with its status and problem details.")
            .AllowAnonymous()
            .Produces<DevPayResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }

    private static HttpRequestMessage ToRequest(HttpRequest request, DevPixWebhook webhook)
    {
        var url = new Uri($"{request.Scheme}://{request.Host.ToUriComponent()}{request.PathBase.ToUriComponent()}{PaymentsWebhookEndpoint.Route}");
        var message = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(webhook.Body) };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.Add(IPixWebhookVerifier.TimestampHeader, webhook.Timestamp);
        message.Headers.Add(IPixWebhookVerifier.SignatureHeader, webhook.Signature);
        return message;
    }

    private static async Task<IResult> ForwardAsync(HttpResponseMessage response, HttpContext http, CancellationToken cancellationToken)
    {
        var problem = response.Content.Headers.ContentType?.MediaType == ProblemContentType
            ? await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken)
            : null;
        problem ??= new ProblemDetails();
        problem.Status = (int)response.StatusCode >= StatusCodes.Status400BadRequest
            ? (int)response.StatusCode
            : StatusCodes.Status502BadGateway;
        problem.Instance = http.Request.Path;

        var result = TypedResults.Problem(problem);
        return response.Headers.RetryAfter?.Delta is { } retryAfter
            ? new RetryAfterResult(result, retryAfter)
            : result;
    }

    internal sealed record DevPayResponse(int Status, Guid EventId);
}

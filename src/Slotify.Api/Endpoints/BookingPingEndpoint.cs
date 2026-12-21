using MediatR;
using Slotify.Api.Errors;
using Slotify.Booking.Application;

namespace Slotify.Api.Endpoints;

internal static class BookingPingEndpoint
{
    public static IEndpointRouteBuilder MapBookingPing(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/booking/ping", async (string? message, string? fail, ISender sender, HttpContext http, CancellationToken cancellationToken) =>
                (await sender.Send(new Ping(message ?? "ping", fail), cancellationToken)).ToHttpResult(http))
            .WithName("BookingPing")
            .AllowAnonymous()
            .Produces<string>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        return app;
    }
}

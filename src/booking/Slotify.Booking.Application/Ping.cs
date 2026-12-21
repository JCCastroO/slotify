using MediatR;
using OperationResult;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Application;

public sealed record Ping(string Message, string? Fail = null) : IRequest<Result<string>>;

internal sealed class PingHandler : IRequestHandler<Ping, Result<string>>
{
    public Task<Result<string>> Handle(Ping request, CancellationToken cancellationToken) =>
        Task.FromResult(request.Fail switch
        {
            "validation" => Result.Error<string>(new BookingException(
                "booking.validation.ping_invalid",
                "The ping request is invalid.",
                new Dictionary<string, string[]> { ["message"] = ["The message is not valid."] })),
            "business" => Result.Error<string>(new BookingException(
                "booking.business.ping_refused", "The ping was refused by a business rule.")),
            "not_found" => Result.Error<string>(new BookingException(
                "booking.not_found.ping_target", "The ping target was not found.")),
            "conflict" => Result.Error<string>(BookingErrors.SlotUnavailable),
            "unexpected" => Result.Error<string>(new BookingException(
                "booking.unexpected.ping_failed", "Internal ping failure details.")),
            _ => Result.Success($"Pong: {request.Message}"),
        });
}

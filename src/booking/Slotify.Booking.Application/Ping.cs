using MediatR;
using OperationResult;

namespace Slotify.Booking.Application;

public sealed record Ping(string Message) : IRequest<Result<string>>;

internal sealed class PingHandler : IRequestHandler<Ping, Result<string>>
{
    public Task<Result<string>> Handle(Ping request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success($"Pong: {request.Message}"));
}

using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Contracts;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Application;

public sealed record RequestDeposit(string BookingId, Guid ClientId) : IRequest<Result<DepositDetails>>;

public sealed record DepositDetails(string Txid, int AmountInCents, string PixCode, DateTimeOffset ExpiresAt);

internal sealed class RequestDepositHandler(
    IBookingDepositContract bookings,
    IChargeRepository charges,
    IPaymentsUnitOfWork unitOfWork,
    IPaymentsTransactions transactions,
    IPixProvider pix,
    TimeProvider timeProvider,
    PaymentsMetrics metrics,
    ILogger<RequestDepositHandler> logger) : IRequestHandler<RequestDeposit, Result<DepositDetails>>
{
    public const string CreatedOutcome = "created";

    public const string ExistingOutcome = "existing";

    public const string BookingNotFoundOutcome = "booking_not_found";

    public const string BookingNotActiveOutcome = "booking_not_active";

    public const string InvalidRequestOutcome = "invalid_request";

    public const string ErrorOutcome = "error";

    public async Task<Result<DepositDetails>> Handle(RequestDeposit request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.BookingId, out var bookingId) || bookingId == Guid.Empty)
        {
            return Fail(PaymentsErrors.InvalidRequest, InvalidRequestOutcome);
        }

        var info = await bookings.GetDepositInfoAsync(bookingId, request.ClientId, cancellationToken);
        if (info.Status != DepositInfoStatus.Found || info.Info is not { } booking)
        {
            return Fail(PaymentsErrors.BookingNotFound, BookingNotFoundOutcome);
        }

        var now = timeProvider.GetUtcNow();
        if (booking.Status != DepositBookingStatus.Pending || booking.ExpiresAt is not { } expiresAt || expiresAt <= now)
        {
            return Fail(PaymentsErrors.BookingNotActive, BookingNotActiveOutcome);
        }

        var result = await transactions.ExecuteAsync(
            ct => CreateOrFindAsync(bookingId, booking.PriceInCents, expiresAt, now, ct),
            null,
            cancellationToken);

        if (!result.TryGetValue(out var outcome))
        {
            if (!ReferenceEquals(result.Exception, PaymentsErrors.ChargeAlreadyExists))
            {
                return Fail(result.Exception!, ErrorOutcome);
            }

            var existing = await charges.GetByBookingIdAsync(bookingId, cancellationToken);
            if (existing is null)
            {
                return Fail(result.Exception!, ErrorOutcome);
            }

            outcome = new Outcome(existing, false);
        }

        metrics.DepositRequested(outcome.Created ? CreatedOutcome : ExistingOutcome);
        return Result.Success(new DepositDetails(
            outcome.Charge.Txid,
            outcome.Charge.AmountInCents,
            outcome.Charge.PixCode,
            outcome.Charge.ExpiresAt));
    }

    private async Task<Result<Outcome>> CreateOrFindAsync(
        Guid bookingId,
        int priceInCents,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var existing = await charges.GetByBookingIdAsync(bookingId, cancellationToken);
        if (existing is not null)
        {
            return Result.Success(new Outcome(existing, false));
        }

        var generated = pix.NewCharge();
        var created = Charge.Create(
            bookingId,
            generated.Txid,
            generated.PixCode,
            DepositCalculator.For(priceInCents),
            expiresAt,
            now);
        if (!created.TryGetValue(out var charge))
        {
            return Result.Error<Outcome>(created.Exception!);
        }

        charges.Add(charge);
        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        return saved.IsSuccess
            ? Result.Success(new Outcome(charge, true))
            : Result.Error<Outcome>(saved.Exception!);
    }

    private Result<DepositDetails> Fail(Exception error, string outcome)
    {
        metrics.DepositRequested(outcome);
        logger.LogInformation("Deposit request refused with outcome {Outcome}", outcome);
        return Result.Error<DepositDetails>(error);
    }

    private sealed record Outcome(Charge Charge, bool Created);
}

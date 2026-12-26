using System.Globalization;
using System.Text.RegularExpressions;
using MediatR;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Booking.Contracts;
using Slotify.Payments.Domain;

namespace Slotify.Payments.Application;

public sealed record ProcessPixWebhook(string? EventId, string? Txid, int? AmountInCents, string? PaidAt) : IRequest<Result>;

internal sealed partial class ProcessPixWebhookHandler(
    IBookingDepositContract bookings,
    IChargeRepository charges,
    IWebhookEvents events,
    IPaymentsUnitOfWork unitOfWork,
    IPaymentsTransactions transactions,
    TimeProvider timeProvider,
    PaymentsMetrics metrics,
    ILogger<ProcessPixWebhookHandler> logger) : IRequestHandler<ProcessPixWebhook, Result>
{
    public const string ConfirmedOutcome = "confirmed";

    public const string AlreadyConfirmedOutcome = "already_confirmed";

    public const string AlreadyProcessedOutcome = "already_processed";

    public const string AmountMismatchOutcome = "amount_mismatch";

    public const string RefundedTooLateOutcome = "refunded_too_late";

    public const string RefundedNotPendingOutcome = "refunded_not_pending";

    public const string ChargeNotFoundOutcome = "charge_not_found";

    public const string InvalidRequestOutcome = "invalid_request";

    public const string TooLateRefundReason = "too_late";

    public const string NotPendingRefundReason = "not_pending";

    public async Task<Result> Handle(ProcessPixWebhook request, CancellationToken cancellationToken)
    {
        if (request.EventId is not { } eventId || !EventIdPattern().IsMatch(eventId)
            || request.Txid is not { } txid || !TxidPattern().IsMatch(txid)
            || request.AmountInCents is not { } amountInCents || amountInCents <= 0
            || !TryParseInstant(request.PaidAt, out var paidAt))
        {
            return Fail(PaymentsErrors.InvalidWebhook, InvalidRequestOutcome);
        }

        var charge = await charges.GetByTxidAsync(txid, cancellationToken);
        if (charge is null)
        {
            return Fail(PaymentsErrors.ChargeNotFound, ChargeNotFoundOutcome);
        }

        // A processed event resent with a different amount must not reach Booking.
        if (await events.IsProcessedAsync(eventId, cancellationToken))
        {
            return Complete(new Applied(charge, AlreadyProcessedOutcome));
        }

        // Booking commits on its own first: if the Payments transaction fails, the retry finishes it.
        BookingOutcome? booking = charge.AmountMatches(amountInCents)
            ? ToOutcome(await bookings.ConfirmPaidAsync(charge.BookingId, paidAt, cancellationToken))
            : null;

        var result = await transactions.ExecuteAsync(
            ct => ApplyAsync(eventId, txid, paidAt, booking, ct),
            null,
            cancellationToken);

        return result.TryGetValue(out var applied) ? Complete(applied) : Result.Error(result.Exception!);
    }

    private async Task<Result<Applied>> ApplyAsync(
        string eventId,
        string txid,
        DateTimeOffset paidAt,
        BookingOutcome? booking,
        CancellationToken cancellationToken)
    {
        var charge = await charges.GetByTxidForUpdateAsync(txid, cancellationToken)
            ?? throw new InvalidOperationException("A charge disappeared while its webhook was being processed.");

        var recorded = await events.TryRecordAsync(eventId, txid, timeProvider.GetUtcNow(), cancellationToken);
        if (!recorded && await events.IsProcessedAsync(eventId, cancellationToken))
        {
            return Result.Success(new Applied(charge, AlreadyProcessedOutcome));
        }

        var outcome = Apply(charge, paidAt, booking);
        var saved = await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!saved.IsSuccess)
        {
            return Result.Error<Applied>(saved.Exception!);
        }

        await events.MarkProcessedAsync(eventId, timeProvider.GetUtcNow(), cancellationToken);
        return Result.Success(new Applied(charge, outcome));
    }

    private static string Apply(Charge charge, DateTimeOffset paidAt, BookingOutcome? booking)
    {
        if (booking is not { } answer)
        {
            charge.ApplyAmountMismatch();
            return AmountMismatchOutcome;
        }

        if (!charge.ApplyPayment(paidAt, answer))
        {
            return AlreadyProcessedOutcome;
        }

        return answer switch
        {
            BookingOutcome.Confirmed => ConfirmedOutcome,
            BookingOutcome.AlreadyConfirmed => AlreadyConfirmedOutcome,
            BookingOutcome.TooLate => RefundedTooLateOutcome,
            BookingOutcome.NotPending => RefundedNotPendingOutcome,
            _ => throw new ArgumentOutOfRangeException(nameof(booking), answer, "Unknown booking outcome."),
        };
    }

    private static BookingOutcome ToOutcome(ConfirmPaidResult result) =>
        result switch
        {
            ConfirmPaidResult.Confirmed => BookingOutcome.Confirmed,
            ConfirmPaidResult.AlreadyConfirmed => BookingOutcome.AlreadyConfirmed,
            ConfirmPaidResult.TooLate => BookingOutcome.TooLate,
            ConfirmPaidResult.NotPending => BookingOutcome.NotPending,
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "Unknown confirm result."),
        };

    private static bool TryParseInstant(string? value, out DateTimeOffset instant)
    {
        instant = default;
        return value is not null
            && InstantPattern().IsMatch(value)
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out instant);
    }

    private Result Complete(Applied applied)
    {
        metrics.WebhookReceived(applied.Outcome);
        if (applied.Outcome == RefundedTooLateOutcome)
        {
            metrics.RefundSimulated(TooLateRefundReason);
        }
        else if (applied.Outcome == RefundedNotPendingOutcome)
        {
            metrics.RefundSimulated(NotPendingRefundReason);
        }

        logger.LogInformation(
            "Pix webhook for booking {BookingId} charge {ChargeId} finished with outcome {Outcome}",
            applied.Charge.BookingId,
            applied.Charge.Id,
            applied.Outcome);
        return Result.Success();
    }

    private Result Fail(Exception error, string outcome)
    {
        metrics.WebhookReceived(outcome);
        logger.LogInformation("Pix webhook refused with outcome {Outcome}", outcome);
        return Result.Error(error);
    }

    [GeneratedRegex(@"^[!-~]{1,100}\z")]
    private static partial Regex EventIdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9]{1,35}\z")]
    internal static partial Regex TxidPattern();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]{1,7})?)?(Z|[+-][0-9]{2}:[0-9]{2})\z")]
    private static partial Regex InstantPattern();

    private sealed record Applied(Charge Charge, string Outcome);
}

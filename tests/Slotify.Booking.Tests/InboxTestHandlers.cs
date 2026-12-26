using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Infrastructure.Persistence;
using Slotify.BuildingBlocks.Messaging;

namespace Slotify.Booking.Tests;

internal sealed class InboxProbe
{
    // One entry per transaction attempt and one per run of the work behind the inbox.
    public ConcurrentQueue<string> Attempts { get; } = new();

    public ConcurrentQueue<string> Runs { get; } = new();

    public Func<string, Task<Result<bool>>> OnWork { get; set; } = _ => Task.FromResult<Result<bool>>(Result.Success(true));
}

internal abstract class InboxTestHandler(
    string consumer,
    IBookingInbox inbox,
    IBookingTransactions transactions,
    BookingDbContext context,
    InboxProbe probe) : IIntegrationEventHandler<OtherOutboxTestEvent>
{
    public async Task HandleAsync(OtherOutboxTestEvent message, CancellationToken cancellationToken)
    {
        var result = await transactions.ExecuteAsync<bool>(
            async ct =>
            {
                probe.Attempts.Enqueue(consumer);
                if (!await inbox.TryAddAsync(message.MessageId, consumer, ct))
                {
                    return Result.Success(false);
                }

                probe.Runs.Enqueue(consumer);
                await context.Database.ExecuteSqlAsync(
                    $"INSERT INTO booking.inbox_test_work (message_id, consumer) VALUES ({message.MessageId}, {consumer})", ct);
                return await probe.OnWork(consumer);
            },
            verifySucceeded: null,
            cancellationToken);

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("The consumer's transaction was rolled back.");
        }
    }
}

internal sealed class FirstInboxTestHandler(
    IBookingInbox inbox, IBookingTransactions transactions, BookingDbContext context, InboxProbe probe)
    : InboxTestHandler(Name, inbox, transactions, context, probe)
{
    public const string Name = "booking.first_inbox_test";
}

internal sealed class SecondInboxTestHandler(
    IBookingInbox inbox, IBookingTransactions transactions, BookingDbContext context, InboxProbe probe)
    : InboxTestHandler(Name, inbox, transactions, context, probe)
{
    public const string Name = "booking.second_inbox_test";
}

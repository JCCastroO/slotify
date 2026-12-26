using Slotify.BuildingBlocks.Messaging;

namespace Slotify.Booking.Tests;

internal enum OutboxTestReason
{
    TooLate,
    NotPending,
}

internal sealed record OutboxTestEvent(Guid MessageId, DateTimeOffset OccurredAt, Guid BookingId, OutboxTestReason Reason)
    : IIntegrationEvent
{
    public const string TypeName = "booking.test_happened.v1";
}

internal sealed record OtherOutboxTestEvent(Guid MessageId, DateTimeOffset OccurredAt) : IIntegrationEvent
{
    public const string TypeName = "booking.other_test_happened.v1";
}

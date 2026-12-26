using Slotify.BuildingBlocks.Messaging;

namespace Slotify.Payments.Tests;

internal sealed record PaymentsTestEvent(Guid MessageId, DateTimeOffset OccurredAt, Guid BookingId) : IIntegrationEvent
{
    public const string TypeName = "payments.test_happened.v1";
}

internal sealed record OtherPaymentsTestEvent(Guid MessageId, DateTimeOffset OccurredAt) : IIntegrationEvent;

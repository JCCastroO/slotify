using Slotify.BuildingBlocks.Messaging;

namespace Slotify.Booking.Tests;

public class OutboxBackoffTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 5)]
    [InlineData(3, 15)]
    [InlineData(4, 60)]
    [InlineData(5, 360)]
    public void A_failed_attempt_waits_longer_each_time(int failedAttempts, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), OutboxBackoff.DelayAfter(failedAttempts));

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public void The_sixth_failed_attempt_has_no_retry(int failedAttempts) =>
        Assert.Null(OutboxBackoff.DelayAfter(failedAttempts));
}

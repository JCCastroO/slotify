namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal sealed class OutboxOptions
{
    public const string SectionSuffix = "Outbox";

    public const int MaxBatchSize = 1000;

    public static readonly TimeSpan LeaseMargin = TimeSpan.FromSeconds(5);

    public bool Enabled { get; set; } = true;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    public int BatchSize { get; set; } = 20;

    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan DeliveryTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public bool IsValid =>
        PollInterval >= TimeSpan.FromMilliseconds(100) && PollInterval <= TimeSpan.FromHours(1)
        && BatchSize is >= 1 and <= MaxBatchSize
        && LeaseDuration <= TimeSpan.FromDays(1)
        && DeliveryTimeout > TimeSpan.Zero && DeliveryTimeout < LeaseDuration
        && LeaseDuration > DeliveryTimeout + LeaseMargin;
}

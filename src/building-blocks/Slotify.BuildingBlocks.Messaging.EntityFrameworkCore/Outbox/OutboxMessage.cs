namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal sealed class OutboxMessage
{
    private OutboxMessage()
    {
    }

    public Guid Id { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public string Payload { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAt { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? ProcessedAt { get; private set; }

    public OutboxStatus Status { get; private set; }

    public string? LastError { get; private set; }

    public static OutboxMessage Pending(Guid id, string type, string payload, DateTimeOffset occurredAt)
    {
        var occurredAtUtc = occurredAt.ToUniversalTime();
        return new OutboxMessage
        {
            Id = id,
            Type = type,
            Payload = payload,
            OccurredAt = occurredAtUtc,
            NextAttemptAt = occurredAtUtc,
            Status = OutboxStatus.Pending,
        };
    }

    public void RecordError(Exception exception) => LastError = OutboxError.Describe(exception);
}

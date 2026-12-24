namespace Slotify.Catalog.Contracts;

public sealed record SchedulingReadResult(SchedulingReadStatus Status, SchedulingData? Data)
{
    public static SchedulingReadResult Failed(SchedulingReadStatus status) => new(status, null);

    public static SchedulingReadResult Found(SchedulingData data) => new(SchedulingReadStatus.Found, data);
}

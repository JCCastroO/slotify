namespace Slotify.ServiceDefaults.Cleanup;

public sealed class CleanupOptions
{
    public const string SectionName = "Cleanup";

    public bool Enabled { get; set; } = true;

    public TimeSpan Interval { get; set; } = TimeSpan.FromDays(1);

    public bool IsValid => Interval > TimeSpan.Zero;
}

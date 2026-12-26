using System.Data.Common;

namespace Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

internal static class OutboxError
{
    public const int MaxLength = 500;

    // Never the message or ToString(): both can carry personal data or SQL values.
    public static string Describe(Exception exception)
    {
        var type = exception.GetType();
        var description = type.FullName ?? type.Name;
        if (FindSqlState(exception) is { } sqlState)
        {
            description = $"{description} (SqlState {sqlState})";
        }

        return description.Length <= MaxLength ? description : description[..MaxLength];
    }

    private static string? FindSqlState(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is DbException { SqlState: { Length: > 0 } sqlState })
            {
                return sqlState;
            }
        }

        return null;
    }
}

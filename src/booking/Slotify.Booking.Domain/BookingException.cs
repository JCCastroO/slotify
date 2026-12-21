namespace Slotify.Booking.Domain;

public sealed class BookingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;

    public string Category => Code.Split('.')[1];
}

namespace Slotify.Booking.Application;

public interface IBookingDeadlockRetryRecorder
{
    void DeadlockRetried();
}

using OperationResult;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class BookingErrorsTests
{
    [Fact]
    public void Success_result_carries_its_value()
    {
        var result = Result.Success(42);

        Assert.True(result.IsSuccess);
        Assert.True(result.TryGetValue(out var value));
        Assert.Equal(42, value);
    }

    [Fact]
    public void Failure_result_carries_the_booking_error_with_category_and_code()
    {
        var result = Result.Error<int>(BookingErrors.SlotUnavailable);

        Assert.False(result.IsSuccess);
        Assert.True(result.ErrorIs<BookingException>());
        var error = Assert.IsType<BookingException>(result.Exception);
        Assert.Equal("booking.conflict.slot_unavailable", error.Code);
        Assert.Equal("conflict", error.Category);
    }
}

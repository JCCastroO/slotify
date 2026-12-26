using System.Text.Json;
using Slotify.BuildingBlocks.Messaging.EntityFrameworkCore.Outbox;

namespace Slotify.Booking.Tests;

public class IntegrationEventJsonTests
{
    private const string Id = "0190a1b2-0000-7000-8000-000000000001";

    private static OutboxTestEvent? Read(string json) =>
        JsonSerializer.Deserialize<OutboxTestEvent>(json, IntegrationEventJson.Options);

    [Fact]
    public void Properties_are_camel_case_enums_are_strings_and_instants_are_utc()
    {
        var message = new OutboxTestEvent(
            Guid.Parse(Id),
            new DateTimeOffset(2030, 5, 6, 10, 0, 0, TimeSpan.FromHours(-3)),
            Guid.Parse(Id),
            OutboxTestReason.NotPending);

        var json = JsonSerializer.Serialize(message, IntegrationEventJson.Options);

        Assert.Equal(
            $$"""{"messageId":"{{Id}}","occurredAt":"2030-05-06T13:00:00+00:00","bookingId":"{{Id}}","reason":"NotPending"}""",
            json.Replace("\\u002B", "+"));
        Assert.Equal(message, Read(json));
    }

    [Fact]
    public void A_missing_required_field_fails_instead_of_becoming_empty()
    {
        var json = $$"""{"messageId":"{{Id}}","occurredAt":"2030-05-06T13:00:00+00:00","reason":"TooLate"}""";

        Assert.Throws<JsonException>(() => Read(json));
    }

    [Fact]
    public void An_unknown_property_is_ignored()
    {
        var json = $$"""{"messageId":"{{Id}}","occurredAt":"2030-05-06T13:00:00+00:00","bookingId":"{{Id}}","reason":"TooLate","added":1}""";

        Assert.Equal(OutboxTestReason.TooLate, Read(json)!.Reason);
    }
}

using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using OperationResult;
using Slotify.Booking.Contracts;
using Slotify.Payments.Application;
using Slotify.Payments.Domain;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class ProcessPixWebhookHandlerTests(PostgresFixture postgres)
{
    private const int Amount = 1500;

    private const string PaidAt = "2026-12-25T12:05:00Z";

    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private readonly FakeTimeProvider clock = new(Now);

    private readonly FakeLogger<ProcessPixWebhookHandler> logger = new();

    private static PaymentsDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<PaymentsDbContext>();
        builder.UsePaymentsNpgsql(connectionString);
        return new PaymentsDbContext(builder.Options);
    }

    private sealed record Seeded(string ConnectionString, Charge Charge);

    private async Task<Seeded> SeedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        Assert.True(Charge.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "00020126pix", Amount, Now.AddMinutes(15), Now)
            .TryGetValue(out var charge));
        context.Charges.Add(charge);
        await context.SaveChangesAsync();
        return new Seeded(connectionString, charge);
    }

    private async Task<Result> SendAsync(Seeded seeded, FakeContract contract, ProcessPixWebhook command)
    {
        await using var context = NewContext(seeded.ConnectionString);
        var handler = new ProcessPixWebhookHandler(
            contract,
            new ChargeRepository(context),
            new WebhookEvents(context),
            context,
            context,
            clock,
            new PaymentsMetrics(meterFactory),
            logger);
        return await handler.Handle(command, default);
    }

    private static ProcessPixWebhook Event(Seeded seeded, string eventId = "evt-1", int amount = Amount) =>
        new(eventId, seeded.Charge.Txid, amount, PaidAt);

    private MetricCollector<long> Received() =>
        new(meterFactory, PaymentsMetrics.MeterName, PaymentsMetrics.WebhooksReceivedName);

    private MetricCollector<long> Refunds() =>
        new(meterFactory, PaymentsMetrics.MeterName, PaymentsMetrics.RefundsSimulatedName);

    private static string[] Tags(MetricCollector<long> collector, string tag) =>
        [.. collector.GetMeasurementSnapshot().Select(measurement => (string)measurement.Tags[tag]!)];

    private static string[] Outcomes(MetricCollector<long> collector) => Tags(collector, PaymentsMetrics.OutcomeTag);

    private static async Task<Charge> ChargeAsync(Seeded seeded)
    {
        await using var context = NewContext(seeded.ConnectionString);
        return await context.Charges.AsNoTracking().SingleAsync();
    }

    private static async Task<List<WebhookEventRecord>> EventsAsync(Seeded seeded)
    {
        await using var context = NewContext(seeded.ConnectionString);
        return await context.WebhookEventRecords.AsNoTracking().OrderBy(record => record.EventId).ToListAsync();
    }

    [Theory]
    [InlineData(ConfirmPaidResult.Confirmed, ChargeStatus.Paid, "confirmed", null)]
    [InlineData(ConfirmPaidResult.AlreadyConfirmed, ChargeStatus.Paid, "already_confirmed", null)]
    [InlineData(ConfirmPaidResult.TooLate, ChargeStatus.Refunded, "refunded_too_late", "too_late")]
    [InlineData(ConfirmPaidResult.NotPending, ChargeStatus.Refunded, "refunded_not_pending", "not_pending")]
    public async Task The_booking_answer_decides_the_charge_and_the_metrics(
        ConfirmPaidResult answer,
        ChargeStatus status,
        string outcome,
        string? refundReason)
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(answer);
        var received = Received();
        var refunds = Refunds();

        var result = await SendAsync(seeded, contract, Event(seeded));

        Assert.True(result.IsSuccess);
        var call = Assert.Single(contract.Calls);
        Assert.Equal((seeded.Charge.BookingId, Now.AddMinutes(5)), call);
        var charge = await ChargeAsync(seeded);
        Assert.Equal(status, charge.Status);
        Assert.Equal(Now.AddMinutes(5), charge.PaidAt);
        Assert.Equal(2, charge.Version);
        var record = Assert.Single(await EventsAsync(seeded));
        Assert.Equal(seeded.Charge.Txid, record.Txid);
        Assert.Equal(Now, record.ProcessedAt);
        Assert.Equal([outcome], Outcomes(received));
        Assert.Equal(refundReason is null ? [] : [refundReason], Tags(refunds, PaymentsMetrics.ReasonTag));
    }

    [Theory]
    [InlineData(Amount - 1)]
    [InlineData(Amount + 1)]
    public async Task A_wrong_amount_is_recorded_as_amount_mismatch_without_confirming(int amount)
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.Confirmed);
        var received = Received();

        var result = await SendAsync(seeded, contract, Event(seeded, amount: amount));

        Assert.True(result.IsSuccess);
        Assert.Empty(contract.Calls);
        var charge = await ChargeAsync(seeded);
        Assert.Equal(ChargeStatus.AmountMismatch, charge.Status);
        Assert.Null(charge.PaidAt);
        Assert.NotNull(Assert.Single(await EventsAsync(seeded)).ProcessedAt);
        Assert.Equal(["amount_mismatch"], Outcomes(received));
    }

    [Fact]
    public async Task A_later_event_with_the_right_amount_pays_a_mismatched_charge()
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.Confirmed);
        await SendAsync(seeded, contract, Event(seeded, amount: 1));

        var result = await SendAsync(seeded, contract, Event(seeded, "evt-2"));

        Assert.True(result.IsSuccess);
        Assert.Single(contract.Calls);
        Assert.Equal(ChargeStatus.Paid, (await ChargeAsync(seeded)).Status);
        Assert.All(await EventsAsync(seeded), record => Assert.NotNull(record.ProcessedAt));
    }

    [Fact]
    public async Task A_processed_event_is_not_applied_again()
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.TooLate);
        var received = Received();
        var refunds = Refunds();
        await SendAsync(seeded, contract, Event(seeded));

        var result = await SendAsync(seeded, contract, Event(seeded));

        Assert.True(result.IsSuccess);
        Assert.Single(contract.Calls);
        Assert.Equal(2, (await ChargeAsync(seeded)).Version);
        Assert.Single(await EventsAsync(seeded));
        Assert.Equal(["refunded_too_late", "already_processed"], Outcomes(received));
        Assert.Single(refunds.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task A_processed_event_resent_with_another_amount_does_not_confirm()
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.Confirmed);
        await SendAsync(seeded, contract, Event(seeded, amount: 1));

        var result = await SendAsync(seeded, contract, Event(seeded));

        Assert.True(result.IsSuccess);
        Assert.Empty(contract.Calls);
        Assert.Equal(ChargeStatus.AmountMismatch, (await ChargeAsync(seeded)).Status);
    }

    [Theory]
    [InlineData(ConfirmPaidResult.Confirmed, ConfirmPaidResult.NotPending, ChargeStatus.Paid)]
    [InlineData(ConfirmPaidResult.TooLate, ConfirmPaidResult.NotPending, ChargeStatus.Refunded)]
    public async Task A_second_event_for_a_settled_charge_is_recorded_and_changes_nothing(
        ConfirmPaidResult first,
        ConfirmPaidResult second,
        ChargeStatus status)
    {
        var seeded = await SeedAsync();
        await SendAsync(seeded, new FakeContract(first), Event(seeded));
        var received = Received();
        var refunds = Refunds();

        var result = await SendAsync(seeded, new FakeContract(second), Event(seeded, "evt-2"));

        Assert.True(result.IsSuccess);
        var charge = await ChargeAsync(seeded);
        Assert.Equal(status, charge.Status);
        Assert.Equal(2, charge.Version);
        var records = await EventsAsync(seeded);
        Assert.Equal(["evt-1", "evt-2"], records.Select(record => record.EventId));
        Assert.All(records, record => Assert.NotNull(record.ProcessedAt));
        Assert.Equal(["already_processed"], Outcomes(received));
        Assert.Empty(refunds.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task An_unknown_txid_is_charge_not_found()
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.Confirmed);
        var received = Received();

        var result = await SendAsync(seeded, contract, Event(seeded) with { Txid = "unknown123" });

        Assert.Same(PaymentsErrors.ChargeNotFound, result.Exception);
        Assert.Equal("payments.not_found.charge", PaymentsErrors.ChargeNotFound.Code);
        Assert.Empty(contract.Calls);
        Assert.Empty(await EventsAsync(seeded));
        Assert.Equal(["charge_not_found"], Outcomes(received));
    }

    public static TheoryData<string?, string?, int?, string?> InvalidEvents()
    {
        const string txid = "abc123";
        return new TheoryData<string?, string?, int?, string?>
        {
            { null, txid, Amount, PaidAt },
            { "", txid, Amount, PaidAt },
            { new string('e', 101), txid, Amount, PaidAt },
            { "evt 1", txid, Amount, PaidAt },
            { "evt-é", txid, Amount, PaidAt },
            { "evt-1\n", txid, Amount, PaidAt },
            { "evt-1", null, Amount, PaidAt },
            { "evt-1", "", Amount, PaidAt },
            { "evt-1", new string('a', 36), Amount, PaidAt },
            { "evt-1", "abc-123", Amount, PaidAt },
            { "evt-1", "abc123\n", Amount, PaidAt },
            { "evt-1", txid, null, PaidAt },
            { "evt-1", txid, 0, PaidAt },
            { "evt-1", txid, -1, PaidAt },
            { "evt-1", txid, Amount, null },
            { "evt-1", txid, Amount, "" },
            { "evt-1", txid, Amount, "2026-12-25" },
            { "evt-1", txid, Amount, "2026-12-25T12:05:00" },
            { "evt-1", txid, Amount, "12/25/2026 12:05:00 +00:00" },
            { "evt-1", txid, Amount, "2026-13-25T12:05:00Z" },
            { "evt-1", txid, Amount, "0001-01-01T00:00:00+01:00" },
        };
    }

    [Theory]
    [MemberData(nameof(InvalidEvents))]
    public async Task An_invalid_field_is_invalid_request(string? eventId, string? txid, int? amount, string? paidAt)
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.Confirmed);
        var received = Received();

        var result = await SendAsync(seeded, contract, new ProcessPixWebhook(eventId, txid, amount, paidAt));

        Assert.Same(PaymentsErrors.InvalidWebhook, result.Exception);
        Assert.Equal("payments.validation.invalid_request", PaymentsErrors.InvalidWebhook.Code);
        Assert.Empty(contract.Calls);
        Assert.Empty(await EventsAsync(seeded));
        Assert.Equal(["invalid_request"], Outcomes(received));
    }

    [Theory]
    [InlineData("2026-12-25T12:05:00Z")]
    [InlineData("2026-12-25T09:05:00-03:00")]
    [InlineData("2026-12-25T12:05:00.0000000+00:00")]
    public async Task The_longest_identifiers_and_any_offset_are_accepted(string paidAt)
    {
        var seeded = await SeedAsync();
        var contract = new FakeContract(ConfirmPaidResult.Confirmed);

        var result = await SendAsync(seeded, contract, Event(seeded, new string('~', 100)) with { PaidAt = paidAt });

        Assert.True(result.IsSuccess);
        Assert.Equal(Now.AddMinutes(5), Assert.Single(contract.Calls).PaidAt);
    }

    [Fact]
    public async Task Logs_carry_only_the_booking_id_the_charge_id_and_the_outcome()
    {
        var seeded = await SeedAsync();

        await SendAsync(seeded, new FakeContract(ConfirmPaidResult.TooLate), Event(seeded, "secret-event-id"));

        var record = Assert.Single(logger.Collector.GetSnapshot());
        Assert.Equal(
            ["BookingId", "ChargeId", "Outcome"],
            record.StructuredState!.Select(pair => pair.Key).Where(key => key != "{OriginalFormat}"));
        Assert.DoesNotContain("secret-event-id", record.Message);
        Assert.DoesNotContain(seeded.Charge.PixCode, record.Message);
    }

    private sealed class FakeContract(ConfirmPaidResult answer) : IBookingDepositContract
    {
        public List<(Guid BookingId, DateTimeOffset PaidAt)> Calls { get; } = [];

        public Task<DepositInfoResult> GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ConfirmPaidResult> ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken cancellationToken)
        {
            Calls.Add((bookingId, paidAt));
            return Task.FromResult(answer);
        }
    }
}

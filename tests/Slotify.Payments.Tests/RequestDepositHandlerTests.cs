using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Slotify.Booking.Contracts;
using Slotify.Payments.Application;
using Slotify.Payments.Domain;
using Slotify.Payments.Infrastructure.Persistence;

namespace Slotify.Payments.Tests;

[Collection(PostgresCollection.Name)]
public class RequestDepositHandlerTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid ClientId = Guid.NewGuid();

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private readonly FakeTimeProvider clock = new(Now);

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static PaymentsDbContext NewContext(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<PaymentsDbContext>();
        builder.UsePaymentsNpgsql(connectionString);
        return new PaymentsDbContext(builder.Options);
    }

    private MetricCollector<long> Collect() =>
        new(meterFactory, PaymentsMetrics.MeterName, PaymentsMetrics.DepositsRequestedName);

    private RequestDepositHandler NewHandler(
        PaymentsDbContext context,
        FakeContract contract,
        Func<ChargeRepository, IChargeRepository>? repository = null)
    {
        var charges = new ChargeRepository(context);
        return new RequestDepositHandler(
            contract,
            repository?.Invoke(charges) ?? charges,
            context,
            context,
            new SimulatedPixProvider(),
            clock,
            new PaymentsMetrics(meterFactory),
            NullLogger<RequestDepositHandler>.Instance);
    }

    private static FakeContract Pending(Guid bookingId, int price = 5001) =>
        new(bookingId, DepositInfoResult.Found(new DepositInfo(price, DepositBookingStatus.Pending, Now.AddMinutes(15))));

    private static string Outcome(MetricCollector<long> collector, int index) =>
        (string)collector.GetMeasurementSnapshot()[index].Tags[PaymentsMetrics.OutcomeTag]!;

    [Fact]
    public async Task First_request_creates_the_charge_and_a_repeat_returns_the_same_one()
    {
        var connectionString = await MigratedAsync();
        var bookingId = Guid.NewGuid();
        var collector = Collect();
        await using var context = NewContext(connectionString);
        var handler = NewHandler(context, Pending(bookingId));

        var first = await handler.Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);
        var repeat = await handler.Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);

        Assert.True(first.TryGetValue(out var created));
        Assert.True(repeat.TryGetValue(out var again));
        Assert.Equal(1501, created.AmountInCents);
        Assert.Equal(Now.AddMinutes(15), created.ExpiresAt);
        Assert.Matches("^[0-9a-f]{32}$", created.Txid);
        Assert.Equal(created, again);
        Assert.Equal(1, await context.Charges.CountAsync());
        Assert.Equal(["created", "existing"], [Outcome(collector, 0), Outcome(collector, 1)]);
    }

    [Fact]
    public async Task A_unique_conflict_on_booking_id_returns_the_existing_charge()
    {
        var connectionString = await MigratedAsync();
        var bookingId = Guid.NewGuid();
        var collector = Collect();
        await using var winner = NewContext(connectionString);
        var winning = await NewHandler(winner, Pending(bookingId)).Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);
        await using var loser = NewContext(connectionString);
        var handler = NewHandler(loser, Pending(bookingId), charges => new StaleOnceRepository(charges));

        var result = await handler.Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);

        Assert.True(result.TryGetValue(out var deposit));
        Assert.True(winning.TryGetValue(out var original));
        Assert.Equal(original, deposit);
        Assert.Equal(1, await loser.Charges.CountAsync());
        Assert.Equal("existing", Outcome(collector, 1));
    }

    [Theory]
    [InlineData(DepositBookingStatus.Confirmed)]
    [InlineData(DepositBookingStatus.Cancelled)]
    [InlineData(DepositBookingStatus.Expired)]
    public async Task A_booking_that_is_not_pending_is_booking_not_active_even_with_an_old_charge(DepositBookingStatus status)
    {
        var connectionString = await MigratedAsync();
        var bookingId = Guid.NewGuid();
        var collector = Collect();
        await using var context = NewContext(connectionString);
        await NewHandler(context, Pending(bookingId)).Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);
        var closed = new FakeContract(bookingId, DepositInfoResult.Found(new DepositInfo(5001, status, null)));

        var result = await NewHandler(context, closed).Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);

        Assert.False(result.IsSuccess);
        Assert.Same(PaymentsErrors.BookingNotActive, result.Exception);
        Assert.Equal("booking_not_active", Outcome(collector, 1));
    }

    [Fact]
    public async Task A_pending_booking_past_its_expiry_is_booking_not_active()
    {
        var connectionString = await MigratedAsync();
        var bookingId = Guid.NewGuid();
        var collector = Collect();
        await using var context = NewContext(connectionString);
        var contract = new FakeContract(bookingId, DepositInfoResult.Found(new DepositInfo(5001, DepositBookingStatus.Pending, Now.AddSeconds(-1))));

        var result = await NewHandler(context, contract).Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);

        Assert.Same(PaymentsErrors.BookingNotActive, result.Exception);
        Assert.Equal(0, await context.Charges.CountAsync());
        Assert.Equal("booking_not_active", Outcome(collector, 0));
    }

    [Fact]
    public async Task An_unknown_or_foreign_booking_is_not_found()
    {
        var connectionString = await MigratedAsync();
        var collector = Collect();
        await using var context = NewContext(connectionString);
        var contract = new FakeContract(Guid.NewGuid(), DepositInfoResult.NotFound);

        var result = await NewHandler(context, contract).Handle(new RequestDeposit(Guid.NewGuid().ToString(), ClientId), default);

        Assert.Same(PaymentsErrors.BookingNotFound, result.Exception);
        Assert.Equal("payments.not_found.booking", PaymentsErrors.BookingNotFound.Code);
        Assert.Equal("booking_not_found", Outcome(collector, 0));
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task A_malformed_id_is_invalid_request(string bookingId)
    {
        var connectionString = await MigratedAsync();
        var collector = Collect();
        await using var context = NewContext(connectionString);

        var result = await NewHandler(context, new FakeContract(Guid.Empty, DepositInfoResult.NotFound))
            .Handle(new RequestDeposit(bookingId, ClientId), default);

        Assert.Same(PaymentsErrors.InvalidRequest, result.Exception);
        Assert.Equal("invalid_request", Outcome(collector, 0));
    }

    [Fact]
    public async Task A_deposit_that_rounds_to_zero_is_refused_without_a_charge()
    {
        var connectionString = await MigratedAsync();
        var bookingId = Guid.NewGuid();
        var collector = Collect();
        await using var context = NewContext(connectionString);

        var result = await NewHandler(context, Pending(bookingId, 0)).Handle(new RequestDeposit(bookingId.ToString(), ClientId), default);

        Assert.Same(PaymentsErrors.InvalidAmount, result.Exception);
        Assert.Equal(0, await context.Charges.CountAsync());
        Assert.Equal("error", Outcome(collector, 0));
    }

    private sealed class FakeContract(Guid expectedBookingId, DepositInfoResult result) : IBookingDepositContract
    {
        public Task<DepositInfoResult> GetDepositInfoAsync(Guid bookingId, Guid clientId, CancellationToken cancellationToken)
        {
            Assert.Equal(ClientId, clientId);
            return Task.FromResult(bookingId == expectedBookingId ? result : DepositInfoResult.NotFound);
        }

        public Task<ConfirmPaidResult> ConfirmPaidAsync(Guid bookingId, DateTimeOffset paidAt, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class StaleOnceRepository(IChargeRepository inner) : IChargeRepository
    {
        private bool stale = true;

        public void Add(Charge charge) => inner.Add(charge);

        public Task<Charge?> GetByTxidForUpdateAsync(string txid, CancellationToken cancellationToken) =>
            inner.GetByTxidForUpdateAsync(txid, cancellationToken);

        public Task<Charge?> GetByTxidAsync(string txid, CancellationToken cancellationToken) =>
            inner.GetByTxidAsync(txid, cancellationToken);

        public Task<Charge?> GetByBookingIdAsync(Guid bookingId, CancellationToken cancellationToken)
        {
            if (!stale)
            {
                return inner.GetByBookingIdAsync(bookingId, cancellationToken);
            }

            stale = false;
            return Task.FromResult<Charge?>(null);
        }
    }
}

using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using OperationResult;
using Slotify.Booking.Application;
using Slotify.Booking.Domain;
using Slotify.Booking.Infrastructure.Persistence;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public partial class BookingExclusionConstraintTests(PostgresFixture postgres)
{
    private const string ConstraintName = "ex_bookings_no_overlap";

    private static readonly DateTimeOffset Ten = new(2030, 5, 6, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset CreatedAt = new(2030, 5, 1, 9, 0, 0, TimeSpan.Zero);

    [GeneratedRegex("'([a-z]+)'::text")]
    private static partial Regex QuotedText();

    private static BookingDbContext NewContext(string connectionString, params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<BookingDbContext>();
        builder.UseBookingNpgsql(connectionString);
        builder.AddInterceptors(interceptors);
        return new BookingDbContext(builder.Options);
    }

    private async Task<string> MigratedAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        return connectionString;
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static async Task InsertAsync(string connectionString, Guid professional, DateTimeOffset start, DateTimeOffset end, string status)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO booking.bookings
              (id, business_id, professional_id, service_id, client_id, starts_at, ends_at,
               service_name, duration_minutes, price_in_cents, currency, status, version, created_at, cancelled_at, cancelled_by, expires_at)
            VALUES
              (@id, @business, @professional, @service, @client, @start, @end,
               'Cut', 60, 5000, 'BRL', @status, 1, @created, @cancelledAt, @cancelledBy, @expiresAt)
            """,
            connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("business", Guid.NewGuid());
        command.Parameters.AddWithValue("professional", professional);
        command.Parameters.AddWithValue("service", Guid.NewGuid());
        command.Parameters.AddWithValue("client", Guid.NewGuid());
        command.Parameters.AddWithValue("start", start);
        command.Parameters.AddWithValue("end", end);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("created", CreatedAt);
        var cancelled = status == "cancelled";
        command.Parameters.AddWithValue("cancelledAt", cancelled ? CreatedAt : (object)DBNull.Value);
        command.Parameters.AddWithValue("cancelledBy", cancelled ? Guid.NewGuid() : (object)DBNull.Value);
        command.Parameters.AddWithValue("expiresAt", status == "pending" ? CreatedAt.AddMinutes(15) : (object)DBNull.Value);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task The_migration_creates_btree_gist_in_public_and_the_exclusion_constraint()
    {
        var connectionString = await MigratedAsync();

        Assert.Equal(1L, await Scalar<long>(connectionString,
            "SELECT count(*) FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'btree_gist' AND n.nspname = 'public'"));
        Assert.Equal(1L, await Scalar<long>(connectionString,
            $"SELECT count(*) FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid JOIN pg_namespace n ON n.oid = t.relnamespace WHERE c.conname = '{ConstraintName}' AND c.contype = 'x' AND n.nspname = 'booking' AND t.relname = 'bookings'"));
    }

    [Fact]
    public async Task A_raw_insert_of_an_overlapping_active_booking_fails_with_23P01_on_the_constraint()
    {
        var connectionString = await MigratedAsync();
        var professional = Guid.NewGuid();
        await InsertAsync(connectionString, professional, Ten, Ten.AddHours(1), "confirmed");

        var failure = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertAsync(connectionString, professional, Ten.AddMinutes(30), Ten.AddMinutes(90), "pending"));

        Assert.Equal(PostgresErrorCodes.ExclusionViolation, failure.SqlState);
        Assert.Equal(ConstraintName, failure.ConstraintName);
    }

    [Fact]
    public async Task A_cancelled_or_expired_booking_does_not_block_and_an_adjacent_booking_is_allowed()
    {
        var connectionString = await MigratedAsync();
        var professional = Guid.NewGuid();
        await InsertAsync(connectionString, professional, Ten, Ten.AddHours(1), "cancelled");
        await InsertAsync(connectionString, professional, Ten, Ten.AddHours(1), "expired");
        await InsertAsync(connectionString, professional, Ten, Ten.AddHours(1), "confirmed");
        await InsertAsync(connectionString, professional, Ten.AddHours(1), Ten.AddHours(2), "pending");
        await InsertAsync(connectionString, professional, Ten.AddHours(-1), Ten, "pending");
        await InsertAsync(connectionString, professional, Ten, Ten.AddHours(1), "cancelled");
        await InsertAsync(connectionString, Guid.NewGuid(), Ten, Ten.AddHours(1), "confirmed");

        Assert.Equal(7L, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings"));
    }

    [Fact]
    public async Task The_constraint_predicate_lists_exactly_the_domains_active_statuses()
    {
        var connectionString = await MigratedAsync();

        var definition = await Scalar<string>(connectionString,
            $"SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = '{ConstraintName}'");

        var predicate = definition[definition.IndexOf("WHERE", StringComparison.Ordinal)..];
        var statuses = QuotedText().Matches(predicate).Select(match => match.Groups[1].Value).Order().ToArray();
        var active = ReservationStatuses.Active.Select(status => status.ToString().ToLowerInvariant()).Order().ToArray();
        Assert.Equal(active, statuses);
        Assert.Equal(["confirmed", "pending"], statuses);
    }

    [Fact]
    public async Task An_overlap_that_skips_the_fast_path_returns_409_slot_taken_through_the_api()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var factory = ApiFactory.Create("Development", connectionString).WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IReservationRepository>();
                services.AddScoped<IReservationRepository>(provider =>
                    new NoFastPathRepository(new ReservationRepository(provider.GetRequiredService<BookingDbContext>())));
            }));
        using var client = factory.CreateClient();
        var owner = await CreateBookingEndpointTests.TokenAsync(client, "owner@example.com", "owner");
        var scenario = await CreateBookingEndpointTests.SeedAsync(client, owner);
        var first = await CreateBookingEndpointTests.TokenAsync(client, "first@example.com", "client");
        var second = await CreateBookingEndpointTests.TokenAsync(client, "second@example.com", "client");
        var url = CreateBookingEndpointTests.Url(scenario.Business);
        var body = CreateBookingEndpointTests.Body(scenario);

        var created = await CreateBookingEndpointTests.SendAsync(client, HttpMethod.Post, url, first, body);
        var rejected = await CreateBookingEndpointTests.SendAsync(client, HttpMethod.Post, url, second, body);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("booking.conflict.slot_taken", problem.GetProperty("code").GetString());
        Assert.Equal(1L, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings"));
    }

    [Fact]
    public async Task The_work_runs_once_when_the_constraint_rejects_the_insert_and_nothing_is_retried()
    {
        var connectionString = await MigratedAsync();
        var counter = new TransactionCounter();
        var professional = Guid.NewGuid();
        await InsertAsync(connectionString, professional, Ten, Ten.AddMinutes(45), "confirmed");
        await using var context = NewContext(connectionString, counter);
        var attempts = 0;

        var result = await ((IBookingTransactions)context).ExecuteAsync<Guid>(
            async ct =>
            {
                attempts++;
                new ReservationRepository(context).Add(Reservation.Create(
                    Guid.NewGuid(), professional, Guid.NewGuid(), Guid.NewGuid(), Ten.AddMinutes(15),
                    new BookedService("Cut", 45, 5000, "BRL"), CreatedAt));
                var saved = await ((IBookingUnitOfWork)context).SaveChangesAsync(ct);
                return saved.IsSuccess ? Result.Success(Guid.NewGuid()) : Result.Error<Guid>(saved.Exception!);
            },
            null,
            default);

        Assert.Same(BookingErrors.SlotTaken, result.Exception);
        Assert.Equal(1, attempts);
        Assert.Equal(1, counter.Started);
        Assert.Equal(1L, await Scalar<long>(connectionString, "SELECT count(*) FROM booking.bookings"));
    }

    private sealed class TransactionCounter : DbTransactionInterceptor
    {
        public int Started { get; private set; }

        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection,
            TransactionEndEventData eventData,
            DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            Started++;
            return base.TransactionStartedAsync(connection, eventData, result, cancellationToken);
        }
    }

    internal sealed class NoFastPathRepository(IReservationRepository inner, bool keepLock = false) : IReservationRepository
    {
        public void Add(Reservation reservation) => inner.Add(reservation);

        public Task<Reservation?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            inner.GetByIdAsync(id, cancellationToken);

        public Task<IReadOnlyList<Reservation>> ListByClientAsync(Guid clientId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            inner.ListByClientAsync(clientId, from, to, cancellationToken);

        public Task<IReadOnlyList<Reservation>> ListByBusinessAsync(Guid businessId, Guid? professionalId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            inner.ListByBusinessAsync(businessId, professionalId, from, to, cancellationToken);

        public Task<Reservation?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken) =>
            inner.GetForUpdateAsync(id, cancellationToken);

        public Task<bool> HasActiveOverlapAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<int> ExpireOverduePendingAsync(Guid professionalId, DateTimeOffset start, DateTimeOffset end, Guid? excludingBookingId, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ExpireOverduePendingAsync(professionalId, start, end, excludingBookingId, now, cancellationToken);

        public Task<int> ExpireAllOverduePendingAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ExpireAllOverduePendingAsync(now, cancellationToken);

        public Task LockProfessionalAsync(Guid professionalId, CancellationToken cancellationToken) =>
            keepLock ? inner.LockProfessionalAsync(professionalId, cancellationToken) : Task.CompletedTask;

        public Task<IReadOnlyList<BusyPeriod>> ListBusyPeriodsAsync(IReadOnlyCollection<Guid> professionalIds, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken cancellationToken) =>
            inner.ListBusyPeriodsAsync(professionalIds, from, to, now, cancellationToken);
    }
}

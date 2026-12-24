using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Slotify.Catalog.Application;
using Slotify.Catalog.Contracts;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure;
using Slotify.Catalog.Infrastructure.Persistence;
using System.Diagnostics.Metrics;
using OperationResult;
using DomainInterval = Slotify.Catalog.Domain.WorkingInterval;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class SchedulingReadContractTests(PostgresFixture postgres)
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private static readonly DateOnly From = new(2027, 1, 10);

    private static readonly DateOnly To = new(2027, 1, 20);

    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    private sealed class Arrangement
    {
        public required ISchedulingReadContract Contract { get; init; }

        public required CatalogDbContext Context { get; init; }

        public required CommandCounter Commands { get; init; }

        public required MetricCollector<long> Calls { get; init; }

        public required Guid BusinessId { get; init; }

        public required Guid ServiceId { get; init; }

        public required List<Guid> Offering { get; init; }

        public Guid InactiveProfessionalId { get; set; }

        public Guid NonOfferingProfessionalId { get; set; }
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public void Reset() => Count = 0;
    }

    private static T Unwrap<T>(Result<T> result) => result.TryGetValue(out var value) ? value : throw new InvalidOperationException();

    private async Task<Arrangement> ArrangeAsync(int offeringProfessionals = 3, bool serviceActive = true)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var counter = new CommandCounter();
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        builder.AddInterceptors(counter);
        var context = new CatalogDbContext(builder.Options);
        await context.Database.MigrateAsync();

        Assert.True(Business.Register(OwnerId, "Barbearia Central", "America/Sao_Paulo").TryGetValue(out var business));
        Assert.True(Service.Create(business.Id, "Corte", 30, 4500).TryGetValue(out var service));
        Assert.True(Service.Create(business.Id, "Barba", 20, 2500).TryGetValue(out var other));
        context.Add(business);
        context.Add(service);
        context.Add(other);

        var offering = new List<Guid>();
        for (var i = 0; i < offeringProfessionals; i++)
        {
            var professional = Unwrap(Professional.Register(business.Id, $"Profissional {i}"));
            Assert.True(professional.AssignService(service).IsSuccess);
            context.Add(professional);
            offering.Add(professional.Id);
            context.WorkingIntervals.Add(Unwrap(DomainInterval.Create(business.Id, professional.Id, DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0))));
            context.WorkingIntervals.Add(Unwrap(DomainInterval.Create(business.Id, professional.Id, DayOfWeek.Monday, new TimeOnly(13, 0), new TimeOnly(18, 0))));
            context.WorkingIntervals.Add(Unwrap(DomainInterval.Create(business.Id, professional.Id, DayOfWeek.Friday, new TimeOnly(9, 0), new TimeOnly(12, 0))));
            context.DaysOff.Add(Unwrap(DayOff.Create(business.Id, professional.Id, new DateOnly(2027, 1, 14), new DateOnly(2027, 1, 15))));
            context.DaysOff.Add(Unwrap(DayOff.Create(business.Id, professional.Id, new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 2))));
        }

        var inactive = Unwrap(Professional.Register(business.Id, "Inativo"));
        Assert.True(inactive.AssignService(service).IsSuccess);
        inactive.Deactivate();
        var notOffering = Unwrap(Professional.Register(business.Id, "Outro servico"));
        Assert.True(notOffering.AssignService(other).IsSuccess);
        context.Add(inactive);
        context.Add(notOffering);

        if (!serviceActive)
        {
            service.Deactivate();
        }

        Assert.True((await ((ICatalogUnitOfWork)context).SaveChangesAsync(default)).IsSuccess);
        context.ChangeTracker.Clear();

        var calls = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ContractCallsName);
        ISchedulingReadContract contract = new SchedulingReadContract(new SchedulingReader(context), new CatalogMetrics(meterFactory));
        return new Arrangement
        {
            Contract = contract,
            Context = context,
            Commands = counter,
            Calls = calls,
            BusinessId = business.Id,
            ServiceId = service.Id,
            Offering = offering,
            InactiveProfessionalId = inactive.Id,
            NonOfferingProfessionalId = notOffering.Id,
        };
    }

    private static string Outcome(MetricCollector<long> calls)
    {
        var measurement = Assert.Single(calls.GetMeasurementSnapshot());
        Assert.Equal(["operation", "outcome"], measurement.Tags.Keys.Order());
        Assert.Equal("get_scheduling_data", measurement.Tags["operation"]);
        return (string)measurement.Tags["outcome"]!;
    }

    private static SchedulingQuery Query(Arrangement arrangement, Guid? professionalId = null) =>
        new(arrangement.BusinessId, arrangement.ServiceId, professionalId, From, To);

    [Fact]
    public async Task Returns_the_zone_the_service_snapshot_and_the_active_professionals_who_do_the_service()
    {
        var arrangement = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement), default);

        Assert.Equal(SchedulingReadStatus.Found, result.Status);
        var data = Assert.IsType<SchedulingData>(result.Data);
        Assert.Equal("America/Sao_Paulo", data.TimeZoneId);
        Assert.Equal(new ServiceSnapshot(arrangement.ServiceId, "Corte", 30, 4500, "BRL", true), data.Service);
        Assert.Equal(arrangement.Offering.Order(), data.Professionals.Select(professional => professional.Id));
        Assert.All(data.Professionals, professional => Assert.Equal(
            [
                new Contracts.WorkingInterval(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0)),
                new Contracts.WorkingInterval(DayOfWeek.Monday, new TimeOnly(13, 0), new TimeOnly(18, 0)),
                new Contracts.WorkingInterval(DayOfWeek.Friday, new TimeOnly(9, 0), new TimeOnly(12, 0)),
            ],
            professional.WorkingIntervals));
        Assert.Equal("found", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task A_range_crossing_a_day_off_returns_it_and_leaves_out_days_off_outside_the_range()
    {
        var arrangement = await ArrangeAsync(offeringProfessionals: 1);
        var query = Query(arrangement) with { From = new DateOnly(2027, 1, 15), To = new DateOnly(2027, 1, 18) };

        var result = await arrangement.Contract.GetSchedulingDataAsync(query, default);

        var professional = Assert.Single(Assert.IsType<SchedulingData>(result.Data).Professionals);
        Assert.Equal([new DayOffRange(new DateOnly(2027, 1, 14), new DateOnly(2027, 1, 15))], professional.DaysOff);
    }

    [Fact]
    public async Task A_range_with_no_day_off_returns_an_empty_list()
    {
        var arrangement = await ArrangeAsync(offeringProfessionals: 1);
        var query = Query(arrangement) with { From = new DateOnly(2027, 1, 16), To = new DateOnly(2027, 1, 18) };

        var result = await arrangement.Contract.GetSchedulingDataAsync(query, default);

        Assert.Empty(Assert.Single(Assert.IsType<SchedulingData>(result.Data).Professionals).DaysOff);
    }

    [Fact]
    public async Task A_given_professional_who_does_the_service_is_the_only_one_returned()
    {
        var arrangement = await ArrangeAsync();
        var chosen = arrangement.Offering[1];

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, chosen), default);

        Assert.Equal(SchedulingReadStatus.Found, result.Status);
        Assert.Equal(chosen, Assert.Single(result.Data!.Professionals).Id);
    }

    [Fact]
    public async Task The_service_with_no_professional_is_found_with_an_empty_list()
    {
        var arrangement = await ArrangeAsync(offeringProfessionals: 0);

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement), default);

        Assert.Equal(SchedulingReadStatus.Found, result.Status);
        Assert.Empty(result.Data!.Professionals);
    }

    [Fact]
    public async Task Reading_takes_at_most_three_round_trips_whatever_the_number_of_professionals()
    {
        var arrangement = await ArrangeAsync(offeringProfessionals: 12);
        arrangement.Commands.Reset();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement), default);

        Assert.Equal(12, result.Data!.Professionals.Count);
        Assert.InRange(arrangement.Commands.Count, 1, 3);
    }

    [Fact]
    public async Task Reading_does_not_track_entities()
    {
        var arrangement = await ArrangeAsync();

        await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement), default);
        await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, arrangement.Offering[0]), default);

        Assert.Empty(arrangement.Context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task An_unknown_business_is_not_found()
    {
        var arrangement = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement) with { BusinessId = Guid.NewGuid() }, default);

        Assert.Equal(new SchedulingReadResult(SchedulingReadStatus.BusinessNotFound, null), result);
        Assert.Equal("business_not_found", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task An_unknown_service_is_not_found()
    {
        var arrangement = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement) with { ServiceId = Guid.NewGuid() }, default);

        Assert.Equal(SchedulingReadStatus.ServiceNotFound, result.Status);
        Assert.Null(result.Data);
        Assert.Equal("service_not_found", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task A_service_of_another_business_is_not_found()
    {
        var arrangement = await ArrangeAsync();
        var other = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement) with { ServiceId = other.ServiceId }, default);

        Assert.Equal(SchedulingReadStatus.ServiceNotFound, result.Status);
    }

    [Fact]
    public async Task An_inactive_service_is_inactive()
    {
        var arrangement = await ArrangeAsync(serviceActive: false);

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement), default);

        Assert.Equal(SchedulingReadStatus.ServiceInactive, result.Status);
        Assert.Null(result.Data);
        Assert.Equal("service_inactive", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task An_unknown_professional_is_not_found()
    {
        var arrangement = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, Guid.NewGuid()), default);

        Assert.Equal(SchedulingReadStatus.ProfessionalNotFound, result.Status);
        Assert.Equal("professional_not_found", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task A_professional_of_another_business_is_not_found()
    {
        var arrangement = await ArrangeAsync();
        var other = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, other.Offering[0]), default);

        Assert.Equal(SchedulingReadStatus.ProfessionalNotFound, result.Status);
    }

    [Fact]
    public async Task An_inactive_professional_is_inactive()
    {
        var arrangement = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, arrangement.InactiveProfessionalId), default);

        Assert.Equal(SchedulingReadStatus.ProfessionalInactive, result.Status);
        Assert.Equal("professional_inactive", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task A_professional_who_does_not_do_the_service_is_not_offered()
    {
        var arrangement = await ArrangeAsync();

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, arrangement.NonOfferingProfessionalId), default);

        Assert.Equal(SchedulingReadStatus.ProfessionalDoesNotOfferService, result.Status);
        Assert.Null(result.Data);
        Assert.Equal("professional_does_not_offer_service", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task An_inactive_service_wins_over_a_professional_problem()
    {
        var arrangement = await ArrangeAsync(serviceActive: false);

        var result = await arrangement.Contract.GetSchedulingDataAsync(Query(arrangement, Guid.NewGuid()), default);

        Assert.Equal(SchedulingReadStatus.ServiceInactive, result.Status);
    }

    [Theory]
    [InlineData("2027-01-20", "2027-01-19")]
    [InlineData("2027-01-01", "2027-03-05")]
    public async Task An_inverted_or_too_long_range_is_invalid_without_reading(string from, string to)
    {
        var arrangement = await ArrangeAsync();
        arrangement.Commands.Reset();
        var query = Query(arrangement) with { From = DateOnly.Parse(from), To = DateOnly.Parse(to) };

        var result = await arrangement.Contract.GetSchedulingDataAsync(query, default);

        Assert.Equal(SchedulingReadStatus.InvalidRange, result.Status);
        Assert.Equal(0, arrangement.Commands.Count);
        Assert.Equal("invalid_range", Outcome(arrangement.Calls));
    }

    [Fact]
    public async Task A_range_of_exactly_62_days_after_the_start_is_valid()
    {
        var arrangement = await ArrangeAsync(offeringProfessionals: 1);
        var query = Query(arrangement) with { From = new DateOnly(2027, 1, 1), To = new DateOnly(2027, 1, 1).AddDays(62) };

        var result = await arrangement.Contract.GetSchedulingDataAsync(query, default);

        Assert.Equal(SchedulingReadStatus.Found, result.Status);
        Assert.Contains(result.Data!.Professionals[0].DaysOff, range => range.Start == new DateOnly(2027, 3, 1));
    }

    [Fact]
    public void The_implementation_is_internal_sealed_and_registered_by_AddCatalogApplication()
    {
        var services = new ServiceCollection().AddCatalogApplication();

        var descriptor = Assert.Single(services, service => service.ServiceType == typeof(ISchedulingReadContract));
        Assert.Equal(typeof(SchedulingReadContract), descriptor.ImplementationType);
        Assert.False(typeof(SchedulingReadContract).IsVisible);
        Assert.True(typeof(SchedulingReadContract).IsSealed);
    }

    [Fact]
    public void AddCatalogModule_registers_the_scheduling_and_ownership_readers()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:" + CatalogModule.ConnectionName] = "Host=localhost;Database=unused";

        builder.AddCatalogModule();

        Assert.Equal(typeof(SchedulingReader), Assert.Single(builder.Services, service => service.ServiceType == typeof(ISchedulingReader)).ImplementationType);
        Assert.Equal(typeof(BusinessOwnershipReader), Assert.Single(builder.Services, service => service.ServiceType == typeof(IBusinessOwnershipReader)).ImplementationType);
    }
}

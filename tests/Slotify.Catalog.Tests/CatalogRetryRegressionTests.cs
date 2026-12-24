using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;
using Slotify.Catalog.Infrastructure.Persistence;

namespace Slotify.Catalog.Tests;

[Collection(PostgresCollection.Name)]
public class CatalogRetryRegressionTests(PostgresFixture postgres)
{
    private static readonly Guid OwnerId = Guid.NewGuid();

    private static PostgresException SerializationFailure() =>
        new("could not serialize access due to concurrent update", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure);

    private sealed class Faults
    {
        public bool FailNextLock { get; set; }

        public bool FailAfterNextCommit { get; set; }

        public int LockQueries { get; set; }

        public int TransactionsStarted { get; set; }
    }

    private sealed class LockInterceptor(Faults faults) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
            {
                faults.LockQueries++;
                if (faults.FailNextLock)
                {
                    faults.FailNextLock = false;
                    throw SerializationFailure();
                }
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CommitInterceptor(Faults faults) : DbTransactionInterceptor
    {
        public override ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection,
            TransactionEndEventData eventData,
            DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            faults.TransactionsStarted++;
            return base.TransactionStartedAsync(connection, eventData, result, cancellationToken);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (faults.FailAfterNextCommit)
            {
                faults.FailAfterNextCommit = false;
                throw SerializationFailure();
            }

            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }

    private sealed class MetricsProbe
    {
        private readonly MetricCollector<long> collector;

        public MetricsProbe(string instrumentName)
        {
            var factory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>();
            Metrics = new CatalogMetrics(factory);
            collector = new MetricCollector<long>(factory, CatalogMetrics.MeterName, instrumentName);
        }

        public CatalogMetrics Metrics { get; }

        public void AssertRecordedOnce(string? outcome = null)
        {
            var measurement = Assert.Single(collector.GetMeasurementSnapshot());
            Assert.Equal(1, measurement.Value);
            if (outcome is not null)
            {
                Assert.Equal(outcome, measurement.Tags[CatalogMetrics.OutcomeTag]);
            }
        }
    }

    private static CatalogDbContext NewContext(string connectionString, Faults? faults = null)
    {
        var builder = new DbContextOptionsBuilder<CatalogDbContext>();
        builder.UseCatalogNpgsql(connectionString);
        if (faults is not null)
        {
            builder.AddInterceptors(new LockInterceptor(faults), new CommitInterceptor(faults));
        }

        return new CatalogDbContext(builder.Options);
    }

    private static async Task<Result<AddedService>> AddServiceAsync(string connectionString, Faults faults, MetricsProbe probe, Guid businessId, string? name)
    {
        await using var context = NewContext(connectionString, faults);
        var handler = new AddServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            context,
            probe.Metrics,
            NullLogger<AddServiceHandler>.Instance);
        return await handler.Handle(new AddService(OwnerId, businessId, name, 30, 2000), default);
    }

    private static async Task<Result<AddedProfessional>> AddProfessionalAsync(string connectionString, Faults faults, MetricsProbe probe, Guid businessId, string? name)
    {
        await using var context = NewContext(connectionString, faults);
        var handler = new AddProfessionalHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            context,
            context,
            probe.Metrics,
            NullLogger<AddProfessionalHandler>.Instance);
        return await handler.Handle(new AddProfessional(OwnerId, businessId, name), default);
    }

    private static async Task<Result> ReactivateServiceAsync(string connectionString, Faults faults, MetricsProbe probe, Guid businessId, Guid serviceId)
    {
        await using var context = NewContext(connectionString, faults);
        var handler = new ReactivateServiceHandler(
            new BusinessRepository(context),
            new ServiceRepository(context),
            context,
            context,
            probe.Metrics,
            NullLogger<ReactivateServiceHandler>.Instance);
        return await handler.Handle(new ReactivateService(OwnerId, businessId, serviceId), default);
    }

    private static async Task<Result> ReactivateProfessionalAsync(string connectionString, Faults faults, MetricsProbe probe, Guid businessId, Guid professionalId)
    {
        await using var context = NewContext(connectionString, faults);
        var handler = new ReactivateProfessionalHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            context,
            context,
            probe.Metrics,
            NullLogger<ReactivateProfessionalHandler>.Instance);
        return await handler.Handle(new ReactivateProfessional(OwnerId, businessId, professionalId), default);
    }

    private static async Task<Result<RegisteredBusiness>> RegisterAsync(string connectionString, Faults faults, MetricsProbe probe, string? name)
    {
        await using var context = NewContext(connectionString, faults);
        var handler = new RegisterBusinessHandler(
            new BusinessRepository(context),
            context,
            context,
            probe.Metrics,
            NullLogger<RegisterBusinessHandler>.Instance);
        return await handler.Handle(new RegisterBusiness(OwnerId, name, "America/Sao_Paulo"), default);
    }

    private async Task<(string ConnectionString, Guid BusinessId, List<Guid> ServiceIds, List<Guid> ProfessionalIds)> SeedAsync(
        int services = 0,
        int inactiveServices = 0,
        int professionals = 0,
        int inactiveProfessionals = 0)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync();
        var business = Business.Register(OwnerId, "Acme", "America/Sao_Paulo").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        context.Businesses.Add(business);
        var serviceIds = new List<Guid>();
        for (var i = 0; i < services + inactiveServices; i++)
        {
            var service = Service.Create(business.Id, $"Seed {i}", 30, 1000).TryGetValue(out var value)
                ? value
                : throw new InvalidOperationException();
            if (i >= services)
            {
                service.Deactivate();
            }

            context.Services.Add(service);
            serviceIds.Add(service.Id);
        }

        var professionalIds = new List<Guid>();
        for (var i = 0; i < professionals + inactiveProfessionals; i++)
        {
            var professional = Professional.Register(business.Id, $"Seed {i}").TryGetValue(out var value)
                ? value
                : throw new InvalidOperationException();
            if (i >= professionals)
            {
                professional.Deactivate();
            }

            context.Professionals.Add(professional);
            professionalIds.Add(professional.Id);
        }

        await context.SaveChangesAsync();
        return (connectionString, business.Id, serviceIds, professionalIds);
    }

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var context = NewContext(connectionString);
        await using var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<bool> ServiceIsActiveAsync(string connectionString, Guid id)
    {
        await using var context = NewContext(connectionString);
        return (await context.Services.AsNoTracking().SingleAsync(item => item.Id == id)).IsActive;
    }

    private static async Task<bool> ProfessionalIsActiveAsync(string connectionString, Guid id)
    {
        await using var context = NewContext(connectionString);
        return (await context.Professionals.AsNoTracking().SingleAsync(item => item.Id == id)).IsActive;
    }

    [Fact]
    public async Task AddService_succeeds_with_one_row_when_the_first_lock_query_fails_transiently()
    {
        var (connectionString, businessId, _, _) = await SeedAsync();
        var faults = new Faults { FailNextLock = true };
        var probe = new MetricsProbe(CatalogMetrics.ServicesAddedName);

        var result = await AddServiceAsync(connectionString, faults, probe, businessId, "Corte");

        Assert.True(result.IsSuccess);
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.services"));
        Assert.Equal(2, faults.LockQueries);
        Assert.Equal(2, faults.TransactionsStarted);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task AddProfessional_succeeds_with_one_row_when_the_first_lock_query_fails_transiently()
    {
        var (connectionString, businessId, _, _) = await SeedAsync();
        var faults = new Faults { FailNextLock = true };
        var probe = new MetricsProbe(CatalogMetrics.ProfessionalsAddedName);

        var result = await AddProfessionalAsync(connectionString, faults, probe, businessId, "Ana");

        Assert.True(result.IsSuccess);
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.professionals"));
        Assert.Equal(2, faults.LockQueries);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task ReactivateService_succeeds_and_activates_the_row_when_the_first_lock_query_fails_transiently()
    {
        var (connectionString, businessId, serviceIds, _) = await SeedAsync(inactiveServices: 1);
        var faults = new Faults { FailNextLock = true };
        var probe = new MetricsProbe(CatalogMetrics.ServicesStatusChangedName);

        var result = await ReactivateServiceAsync(connectionString, faults, probe, businessId, serviceIds[0]);

        Assert.True(result.IsSuccess);
        Assert.True(await ServiceIsActiveAsync(connectionString, serviceIds[0]));
        Assert.Equal(2, faults.LockQueries);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task ReactivateProfessional_succeeds_and_activates_the_row_when_the_first_lock_query_fails_transiently()
    {
        var (connectionString, businessId, _, professionalIds) = await SeedAsync(inactiveProfessionals: 1);
        var faults = new Faults { FailNextLock = true };
        var probe = new MetricsProbe(CatalogMetrics.ProfessionalsStatusChangedName);

        var result = await ReactivateProfessionalAsync(connectionString, faults, probe, businessId, professionalIds[0]);

        Assert.True(result.IsSuccess);
        Assert.True(await ProfessionalIsActiveAsync(connectionString, professionalIds[0]));
        Assert.Equal(2, faults.LockQueries);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task AddService_returns_the_same_id_with_one_row_when_the_commit_outcome_is_unknown()
    {
        var (connectionString, businessId, _, _) = await SeedAsync();
        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.ServicesAddedName);

        var result = await AddServiceAsync(connectionString, faults, probe, businessId, "Corte");

        Assert.True(result.TryGetValue(out var added));
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.services"));
        Assert.Equal(1L, await ScalarAsync(connectionString, $"SELECT count(*) FROM catalog.services WHERE id = '{added.Id}'"));
        Assert.Equal(1, faults.TransactionsStarted);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task AddProfessional_returns_the_same_id_with_one_row_when_the_commit_outcome_is_unknown()
    {
        var (connectionString, businessId, _, _) = await SeedAsync();
        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.ProfessionalsAddedName);

        var result = await AddProfessionalAsync(connectionString, faults, probe, businessId, "Ana");

        Assert.True(result.TryGetValue(out var added));
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.professionals"));
        Assert.Equal(1L, await ScalarAsync(connectionString, $"SELECT count(*) FROM catalog.professionals WHERE id = '{added.Id}'"));
        Assert.Equal(1, faults.TransactionsStarted);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task ReactivateService_succeeds_with_an_active_row_when_the_commit_outcome_is_unknown()
    {
        var (connectionString, businessId, serviceIds, _) = await SeedAsync(inactiveServices: 1);
        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.ServicesStatusChangedName);

        var result = await ReactivateServiceAsync(connectionString, faults, probe, businessId, serviceIds[0]);

        Assert.True(result.IsSuccess);
        Assert.True(await ServiceIsActiveAsync(connectionString, serviceIds[0]));
        probe.AssertRecordedOnce();
    }

    [Fact]
    public async Task ReactivateProfessional_succeeds_with_an_active_row_when_the_commit_outcome_is_unknown()
    {
        var (connectionString, businessId, _, professionalIds) = await SeedAsync(inactiveProfessionals: 1);
        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.ProfessionalsStatusChangedName);

        var result = await ReactivateProfessionalAsync(connectionString, faults, probe, businessId, professionalIds[0]);

        Assert.True(result.IsSuccess);
        Assert.True(await ProfessionalIsActiveAsync(connectionString, professionalIds[0]));
        probe.AssertRecordedOnce();
    }

    [Fact]
    public async Task RegisterBusiness_returns_the_same_id_without_a_conflict_when_the_commit_outcome_is_unknown()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync();
        }

        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.BusinessesRegisteredName);

        var result = await RegisterAsync(connectionString, faults, probe, "Barbearia Central");

        Assert.True(result.TryGetValue(out var registered));
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.businesses"));
        Assert.Equal(1L, await ScalarAsync(connectionString, $"SELECT count(*) FROM catalog.businesses WHERE id = '{registered.Id}'"));
        Assert.Equal(1, faults.TransactionsStarted);
        probe.AssertRecordedOnce("success");
    }

    private static async Task<Result<DayOff>> AddDayOffAsync(string connectionString, Faults faults, MetricsProbe probe, Guid businessId, Guid professionalId, string start, string end)
    {
        await using var context = NewContext(connectionString, faults);
        var handler = new AddDayOffHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            new DayOffRepository(context),
            context,
            context,
            probe.Metrics,
            NullLogger<AddDayOffHandler>.Instance);
        return await handler.Handle(new AddDayOff(OwnerId, businessId, professionalId, start, end), default);
    }

    [Fact]
    public async Task AddDayOff_returns_the_same_id_with_one_row_when_the_commit_outcome_is_unknown()
    {
        var (connectionString, businessId, _, professionalIds) = await SeedAsync(professionals: 1);
        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.DaysOffAddedName);

        var result = await AddDayOffAsync(connectionString, faults, probe, businessId, professionalIds[0], "2027-01-04", "2027-01-08");

        Assert.True(result.TryGetValue(out var added));
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.days_off"));
        Assert.Equal(1L, await ScalarAsync(connectionString, $"SELECT count(*) FROM catalog.days_off WHERE id = '{added.Id}'"));
        Assert.Equal(1, faults.TransactionsStarted);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task RemoveDayOff_succeeds_instead_of_404_when_the_commit_outcome_is_unknown()
    {
        var (connectionString, businessId, _, professionalIds) = await SeedAsync(professionals: 1);
        var seeded = await AddDayOffAsync(connectionString, new Faults(), new MetricsProbe(CatalogMetrics.DaysOffAddedName), businessId, professionalIds[0], "2027-01-04", "2027-01-08");
        Assert.True(seeded.TryGetValue(out var dayOff));
        var faults = new Faults { FailAfterNextCommit = true };
        var probe = new MetricsProbe(CatalogMetrics.DaysOffRemovalsName);

        await using var context = NewContext(connectionString, faults);
        var handler = new RemoveDayOffHandler(
            new BusinessRepository(context),
            new ProfessionalRepository(context),
            new DayOffRepository(context),
            context,
            probe.Metrics,
            NullLogger<RemoveDayOffHandler>.Instance);
        var result = await handler.Handle(new RemoveDayOff(OwnerId, businessId, professionalIds[0], dayOff.Id), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(0L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.days_off"));
        Assert.Equal(1, faults.TransactionsStarted);
        probe.AssertRecordedOnce("success");
    }

    [Fact]
    public async Task AddDayOff_overlap_runs_the_work_once_and_is_not_retried()
    {
        var (connectionString, businessId, _, professionalIds) = await SeedAsync(professionals: 1);
        var probe = new MetricsProbe(CatalogMetrics.DaysOffAddedName);
        await AddDayOffAsync(connectionString, new Faults(), new MetricsProbe(CatalogMetrics.DaysOffAddedName), businessId, professionalIds[0], "2027-01-04", "2027-01-08");

        var faults = new Faults();
        var result = await AddDayOffAsync(connectionString, faults, probe, businessId, professionalIds[0], "2027-01-08", "2027-01-09");

        Assert.Same(CatalogErrors.DayOffOverlap, result.Exception);
        Assert.Equal(1, faults.TransactionsStarted);
        Assert.Equal(1L, await ScalarAsync(connectionString, "SELECT count(*) FROM catalog.days_off"));
        probe.AssertRecordedOnce("overlap");
    }

    [Fact]
    public async Task AddService_business_errors_run_the_work_once()
    {
        var (connectionString, businessId, _, _) = await SeedAsync(services: Service.MaxPerBusiness);
        var probe = new MetricsProbe(CatalogMetrics.ServicesAddedName);

        var limit = new Faults();
        var limitResult = await AddServiceAsync(connectionString, limit, probe, businessId, "One more");
        Assert.Same(CatalogErrors.ServiceLimitReached, limitResult.Exception);
        Assert.Equal(1, limit.TransactionsStarted);
        Assert.Equal(1, limit.LockQueries);

        var notFound = new Faults();
        var notFoundResult = await AddServiceAsync(connectionString, notFound, probe, Guid.NewGuid(), "One more");
        Assert.Same(CatalogErrors.BusinessNotFound, notFoundResult.Exception);
        Assert.Equal(1, notFound.TransactionsStarted);
        Assert.Equal(1, notFound.LockQueries);

        var invalid = new Faults();
        var invalidResult = await AddServiceAsync(connectionString, invalid, probe, businessId, "");
        Assert.IsType<CatalogException>(invalidResult.Exception);
        Assert.Equal(1, invalid.TransactionsStarted);
        Assert.Equal(1, invalid.LockQueries);
    }

    [Fact]
    public async Task AddService_name_taken_runs_the_work_once()
    {
        var (connectionString, businessId, _, _) = await SeedAsync(services: 1);
        var faults = new Faults();
        var probe = new MetricsProbe(CatalogMetrics.ServicesAddedName);

        var result = await AddServiceAsync(connectionString, faults, probe, businessId, "seed 0");

        Assert.Same(CatalogErrors.ServiceNameTaken, result.Exception);
        Assert.Equal(1, faults.TransactionsStarted);
        Assert.Equal(1, faults.LockQueries);
        probe.AssertRecordedOnce("duplicate");
    }

    [Fact]
    public async Task AddProfessional_business_errors_run_the_work_once()
    {
        var (connectionString, businessId, _, _) = await SeedAsync(professionals: Professional.MaxPerBusiness);
        var probe = new MetricsProbe(CatalogMetrics.ProfessionalsAddedName);

        var limit = new Faults();
        var limitResult = await AddProfessionalAsync(connectionString, limit, probe, businessId, "One more");
        Assert.Same(CatalogErrors.ProfessionalLimitReached, limitResult.Exception);
        Assert.Equal(1, limit.TransactionsStarted);

        var notFound = new Faults();
        var notFoundResult = await AddProfessionalAsync(connectionString, notFound, probe, Guid.NewGuid(), "One more");
        Assert.Same(CatalogErrors.BusinessNotFound, notFoundResult.Exception);
        Assert.Equal(1, notFound.TransactionsStarted);

        var invalid = new Faults();
        var invalidResult = await AddProfessionalAsync(connectionString, invalid, probe, businessId, "");
        Assert.IsType<CatalogException>(invalidResult.Exception);
        Assert.Equal(1, invalid.TransactionsStarted);
    }

    [Fact]
    public async Task Reactivate_business_errors_run_the_work_once()
    {
        var (connectionString, businessId, serviceIds, professionalIds) = await SeedAsync(
            services: Service.MaxPerBusiness,
            inactiveServices: 1,
            professionals: Professional.MaxPerBusiness,
            inactiveProfessionals: 1);

        var serviceLimit = new Faults();
        var serviceLimitResult = await ReactivateServiceAsync(connectionString, serviceLimit, new MetricsProbe(CatalogMetrics.ServicesStatusChangedName), businessId, serviceIds[^1]);
        Assert.Same(CatalogErrors.ServiceLimitReached, serviceLimitResult.Exception);
        Assert.Equal(1, serviceLimit.TransactionsStarted);

        var serviceMissing = new Faults();
        var serviceMissingResult = await ReactivateServiceAsync(connectionString, serviceMissing, new MetricsProbe(CatalogMetrics.ServicesStatusChangedName), businessId, Guid.NewGuid());
        Assert.Same(CatalogErrors.ServiceNotFound, serviceMissingResult.Exception);
        Assert.Equal(1, serviceMissing.TransactionsStarted);

        var professionalLimit = new Faults();
        var professionalLimitResult = await ReactivateProfessionalAsync(connectionString, professionalLimit, new MetricsProbe(CatalogMetrics.ProfessionalsStatusChangedName), businessId, professionalIds[^1]);
        Assert.Same(CatalogErrors.ProfessionalLimitReached, professionalLimitResult.Exception);
        Assert.Equal(1, professionalLimit.TransactionsStarted);

        var businessMissing = new Faults();
        var businessMissingResult = await ReactivateProfessionalAsync(connectionString, businessMissing, new MetricsProbe(CatalogMetrics.ProfessionalsStatusChangedName), Guid.NewGuid(), professionalIds[0]);
        Assert.Same(CatalogErrors.BusinessNotFound, businessMissingResult.Exception);
        Assert.Equal(1, businessMissing.TransactionsStarted);
    }

    [Fact]
    public async Task RegisterBusiness_business_errors_run_the_work_once()
    {
        var (connectionString, _, _, _) = await SeedAsync();
        var probe = new MetricsProbe(CatalogMetrics.BusinessesRegisteredName);

        var taken = new Faults();
        var takenResult = await RegisterAsync(connectionString, taken, probe, "acme");
        Assert.Same(CatalogErrors.BusinessNameTaken, takenResult.Exception);
        Assert.Equal(1, taken.TransactionsStarted);

        var invalid = new Faults();
        var invalidResult = await RegisterAsync(connectionString, invalid, probe, "");
        Assert.IsType<CatalogException>(invalidResult.Exception);
        Assert.Equal(1, invalid.TransactionsStarted);
    }
}

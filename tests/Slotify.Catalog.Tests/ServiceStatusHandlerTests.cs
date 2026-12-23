using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class ServiceStatusHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Service service;
    private readonly FakeServices services;
    private readonly List<string> calls = [];
    private readonly FakeUnitOfWork unitOfWork;
    private readonly FakeCatalogTransactions transactions;
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public ServiceStatusHandlerTests()
    {
        unitOfWork = new FakeUnitOfWork(calls);
        transactions = new FakeCatalogTransactions(calls);
        service = NewService("Corte");
        services = new FakeServices(service, calls);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ServicesStatusChangedName);
    }

    private DeactivateServiceHandler Deactivator() => new(
        new FakeBusinesses(business, calls),
        services,
        unitOfWork,
        new CatalogMetrics(meterFactory),
        NullLogger<DeactivateServiceHandler>.Instance);

    private ReactivateServiceHandler Reactivator() => new(
        new FakeBusinesses(business, calls),
        services,
        unitOfWork,
        transactions,
        new CatalogMetrics(meterFactory),
        NullLogger<ReactivateServiceHandler>.Instance);

    private Task<Result> Deactivate(Guid? ownerId = null, Guid? businessId = null, Guid? serviceId = null) =>
        Deactivator().Handle(new DeactivateService(ownerId ?? OwnerId, businessId ?? business.Id, serviceId ?? service.Id), default);

    private Task<Result> Reactivate(Guid? ownerId = null, Guid? businessId = null, Guid? serviceId = null) =>
        Reactivator().Handle(new ReactivateService(ownerId ?? OwnerId, businessId ?? business.Id, serviceId ?? service.Id), default);

    private void AssertCounted(string action, string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal(2, measurement.Tags.Count);
        Assert.Equal(action, measurement.Tags["action"]);
        Assert.Equal(outcome, measurement.Tags["outcome"]);
    }

    private Service NewService(string name)
    {
        return Service.Create(business.Id, name, 30, 1000).TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
    }

    [Fact]
    public async Task Deactivate_success_flips_the_flag_saves_once_and_counts()
    {
        var result = await Deactivate();

        Assert.True(result.IsSuccess);
        Assert.False(service.IsActive);
        Assert.Equal(1, unitOfWork.SaveCalls);
        AssertCounted("deactivate", "success");
    }

    [Fact]
    public async Task Deactivate_when_already_inactive_succeeds_without_saving_and_counts_unchanged()
    {
        service.Deactivate();

        var result = await Deactivate();

        Assert.True(result.IsSuccess);
        Assert.False(service.IsActive);
        Assert.Equal(0, unitOfWork.SaveCalls);
        AssertCounted("deactivate", "unchanged");
    }

    [Fact]
    public async Task Deactivate_unknown_business_foreign_owner_or_foreign_service_is_not_found()
    {
        var other = Service.Create(Guid.NewGuid(), "Outro", 30, 1000).TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        services.Add(other);

        var unknownBusiness = await Deactivate(businessId: Guid.NewGuid());
        var foreignOwner = await Deactivate(ownerId: Guid.NewGuid());
        var unknownService = await Deactivate(serviceId: Guid.NewGuid());
        var foreignService = await Deactivate(serviceId: other.Id);

        Assert.Same(CatalogErrors.BusinessNotFound, unknownBusiness.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, foreignOwner.Exception);
        Assert.Same(CatalogErrors.ServiceNotFound, unknownService.Exception);
        Assert.Same(CatalogErrors.ServiceNotFound, foreignService.Exception);
        Assert.True(service.IsActive);
        Assert.True(other.IsActive);
        Assert.Equal(0, unitOfWork.SaveCalls);
        var measurements = counter.GetMeasurementSnapshot();
        Assert.Equal(4, measurements.Count);
        Assert.All(measurements, m =>
        {
            Assert.Equal("deactivate", m.Tags["action"]);
            Assert.Equal("not_found", m.Tags["outcome"]);
        });
    }

    [Fact]
    public async Task Deactivate_returns_other_save_failures_without_counting()
    {
        var failure = new InvalidOperationException("db down");
        unitOfWork.Outcome = Result.Error(failure);

        var result = await Deactivate();

        Assert.Same(failure, result.Exception);
        Assert.Empty(counter.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Reactivate_success_locks_counts_saves_commits_and_counts()
    {
        service.Deactivate();
        services.ActiveCount = 5;

        var result = await Reactivate();

        Assert.True(result.IsSuccess);
        Assert.True(service.IsActive);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(["begin", "lock", "count", "save", "commit"], calls);
        AssertCounted("reactivate", "success");
    }

    [Fact]
    public async Task Reactivate_when_already_active_is_unchanged_and_never_checks_the_limit()
    {
        services.ActiveCount = Service.MaxPerBusiness;

        var result = await Reactivate();

        Assert.True(result.IsSuccess);
        Assert.True(service.IsActive);
        Assert.DoesNotContain("count", calls);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal(1, transactions.Commits);
        AssertCounted("reactivate", "unchanged");
    }

    [Fact]
    public async Task Reactivate_at_the_limit_returns_limit_reached_and_leaves_the_service_inactive()
    {
        service.Deactivate();
        services.ActiveCount = Service.MaxPerBusiness;

        var result = await Reactivate();

        Assert.Same(CatalogErrors.ServiceLimitReached, result.Exception);
        Assert.Equal("catalog.conflict.service_limit_reached", ((CatalogException)result.Exception!).Code);
        Assert.False(service.IsActive);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal(0, transactions.Commits);
        AssertCounted("reactivate", "limit_reached");
    }

    [Fact]
    public async Task Reactivate_just_below_the_limit_succeeds()
    {
        service.Deactivate();
        services.ActiveCount = Service.MaxPerBusiness - 1;

        var result = await Reactivate();

        Assert.True(result.IsSuccess);
        Assert.True(service.IsActive);
        AssertCounted("reactivate", "success");
    }

    [Fact]
    public async Task Reactivate_unknown_business_foreign_owner_or_foreign_service_is_not_found()
    {
        service.Deactivate();
        var other = Service.Create(Guid.NewGuid(), "Outro", 30, 1000).TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        other.Deactivate();
        services.Add(other);

        var unknownBusiness = await Reactivate(businessId: Guid.NewGuid());
        var foreignOwner = await Reactivate(ownerId: Guid.NewGuid());
        var unknownService = await Reactivate(serviceId: Guid.NewGuid());
        var foreignService = await Reactivate(serviceId: other.Id);

        Assert.Same(CatalogErrors.BusinessNotFound, unknownBusiness.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, foreignOwner.Exception);
        Assert.Same(CatalogErrors.ServiceNotFound, unknownService.Exception);
        Assert.Same(CatalogErrors.ServiceNotFound, foreignService.Exception);
        Assert.False(service.IsActive);
        Assert.False(other.IsActive);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal(0, transactions.Commits);
        var measurements = counter.GetMeasurementSnapshot();
        Assert.Equal(4, measurements.Count);
        Assert.All(measurements, m =>
        {
            Assert.Equal("reactivate", m.Tags["action"]);
            Assert.Equal("not_found", m.Tags["outcome"]);
        });
    }

    [Fact]
    public async Task Reactivate_returns_save_failures_without_committing_or_counting()
    {
        service.Deactivate();
        var failure = new InvalidOperationException("db down");
        unitOfWork.Outcome = Result.Error(failure);

        var result = await Reactivate();

        Assert.Same(failure, result.Exception);
        Assert.Equal(0, transactions.Commits);
        Assert.Empty(counter.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Reactivate_work_run_twice_after_a_rolled_back_attempt_has_one_effect_and_counts_once()
    {
        service.Deactivate();
        transactions.Attempts = 2;
        transactions.OnRollback = () => service.Deactivate();

        var result = await Reactivate();

        Assert.True(result.IsSuccess);
        Assert.True(service.IsActive);
        Assert.Equal(2, unitOfWork.SaveCalls);
        Assert.Equal(2, transactions.Begun);
        Assert.Equal(1, transactions.Commits);
        Assert.Equal(1, transactions.Rollbacks);
        Assert.Equal(2, calls.Count(call => call == "lock"));
        AssertCounted("reactivate", "success");
    }

    [Fact]
    public async Task Reactivate_commit_with_unknown_outcome_that_was_lost_runs_again_and_counts_success_once()
    {
        service.Deactivate();
        transactions.CommitUnknown = true;
        transactions.OnRollback = () => service.Deactivate();

        var result = await Reactivate();

        Assert.True(result.IsSuccess);
        Assert.True(service.IsActive);
        Assert.Empty(transactions.VerifiedWith);
        Assert.Equal(2, unitOfWork.SaveCalls);
        AssertCounted("reactivate", "success");
    }

    [Fact]
    public async Task Reactivate_commit_with_unknown_outcome_that_persisted_returns_success_counted_once_as_unchanged()
    {
        service.Deactivate();
        transactions.CommitUnknown = true;
        transactions.CommitUnknownPersisted = true;

        var result = await Reactivate();

        Assert.True(result.IsSuccess);
        Assert.True(service.IsActive);
        Assert.Empty(transactions.VerifiedWith);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(2, transactions.Begun);
        Assert.Equal(1, transactions.Commits);
        AssertCounted("reactivate", "unchanged");
    }

    [Fact]
    public async Task The_module_registration_wires_both_handlers_through_mediator()
    {
        var collection = new ServiceCollection();
        collection.AddLogging().AddMetrics();
        collection.AddCatalogApplication();
        collection.AddSingleton<IBusinessRepository>(new FakeBusinesses(business, calls));
        collection.AddSingleton<IServiceRepository>(services);
        collection.AddSingleton<ICatalogUnitOfWork>(unitOfWork);
        collection.AddSingleton<ICatalogTransactions>(transactions);
        await using var provider = collection.BuildServiceProvider();
        var mediator = provider.GetRequiredService<MediatR.IMediator>();

        var deactivated = await mediator.Send(new DeactivateService(OwnerId, business.Id, service.Id));
        var reactivated = await mediator.Send(new ReactivateService(OwnerId, business.Id, service.Id));

        Assert.True(deactivated.IsSuccess);
        Assert.True(reactivated.IsSuccess);
        Assert.True(service.IsActive);
    }

    private sealed class FakeBusinesses(Business business, List<string> calls) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken)
        {
            calls.Add("lock");
            return Task.FromResult<Business?>(business.Id == id && business.OwnerId == ownerId ? business : null);
        }
    }

    private sealed class FakeServices : IServiceRepository
    {
        private readonly List<string> calls;

        private readonly List<Service> items = [];

        public FakeServices(Service first, List<string> calls)
        {
            this.calls = calls;
            items.Add(first);
        }

        public int ActiveCount { get; set; }

        public void Add(Service service) => items.Add(service);

        public Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(service => service.Id == id));

        public Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken)
        {
            calls.Add("count");
            return Task.FromResult(ActiveCount);
        }

        public Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeUnitOfWork(List<string> calls) : ICatalogUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Result Outcome { get; set; } = Result.Success();

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            calls.Add("save");
            return Task.FromResult(Outcome);
        }
    }
}

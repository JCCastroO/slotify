using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class AddServiceHandlerTests
{
    private const string SecretName = "Corte Secreto";

    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly List<string> calls = [];
    private readonly FakeServiceRepository services;
    private readonly FakeUnitOfWork unitOfWork;
    private readonly FakeCatalogTransactions transactions;
    private readonly CapturingLoggerProvider logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly FakeBusinessRepository businesses;

    public AddServiceHandlerTests()
    {
        services = new FakeServiceRepository(calls);
        transactions = new FakeCatalogTransactions(calls);
        businesses = new FakeBusinessRepository(business, calls);
        unitOfWork = new FakeUnitOfWork(services);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ServicesAddedName);
    }

    private AddServiceHandler CreateHandler() => new(
        businesses,
        services,
        unitOfWork,
        transactions,
        new CatalogMetrics(meterFactory),
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<AddServiceHandler>());

    private AddService Command(string? name = "Corte", int duration = 30, int price = 5000, Guid? ownerId = null, Guid? businessId = null) =>
        new(ownerId ?? OwnerId, businessId ?? business.Id, name, duration, price);

    private string Outcome()
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        return (string)tag.Value!;
    }

    [Fact]
    public async Task Success_adds_the_service_saves_once_commits_and_counts()
    {
        var result = await CreateHandler().Handle(Command("  Corte  ", 45, 7550), default);

        Assert.True(result.TryGetValue(out var added));
        var service = Assert.Single(services.Added);
        Assert.Equal(service.Id, added.Id);
        Assert.Equal(business.Id, added.BusinessId);
        Assert.Equal("Corte", added.Name);
        Assert.Equal(45, added.DurationMinutes);
        Assert.Equal(7550, added.PriceInCents);
        Assert.Equal("BRL", added.Currency);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(1, transactions.Begun);
        Assert.Equal(1, transactions.Commits);
        Assert.Equal(0, transactions.Rollbacks);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Unknown_business_returns_not_found_without_saving()
    {
        var result = await CreateHandler().Handle(Command(businessId: Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        AssertNothingSaved();
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Business_of_another_owner_returns_the_same_not_found()
    {
        var result = await CreateHandler().Handle(Command(ownerId: Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        Assert.Equal("catalog.not_found.business", ((CatalogException)result.Exception!).Code);
        AssertNothingSaved();
        Assert.Equal("not_found", Outcome());
    }

    [Theory]
    [InlineData(null, 30, 5000)]
    [InlineData("", 30, 5000)]
    [InlineData("Corte", 7, 5000)]
    [InlineData("Corte", 30, -1)]
    public async Task Invalid_input_returns_the_validation_code_without_saving(string? name, int duration, int price)
    {
        var result = await CreateHandler().Handle(Command(name, duration, price), default);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.service_invalid", error.Code);
        AssertNothingSaved();
        Assert.Equal("invalid", Outcome());
    }

    [Fact]
    public async Task Duplicate_name_returns_service_name_taken_after_a_single_save_and_no_commit()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);

        var result = await CreateHandler().Handle(Command(), default);

        Assert.Same(CatalogErrors.ServiceNameTaken, result.Exception);
        Assert.Equal("catalog.conflict.service_name_taken", ((CatalogException)result.Exception!).Code);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(0, transactions.Commits);
        Assert.Equal(1, transactions.Rollbacks);
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public async Task Duplicate_of_an_active_service_carries_no_existing_id()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);
        services.ExistingByName = Service.Create(business.Id, "Corte", 30, 1000).TryGetValue(out var active)
            ? active
            : throw new InvalidOperationException();

        var result = await CreateHandler().Handle(Command(), default);

        Assert.False(result.Exception!.Data.Contains(CatalogException.ExistingServiceIdDataKey));
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public async Task Duplicate_of_an_inactive_service_carries_its_id_and_suggests_reactivating_or_renaming()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);
        var inactive = Service.Create(business.Id, "Corte", 30, 1000).TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        inactive.Deactivate();
        services.ExistingByName = inactive;

        var result = await CreateHandler().Handle(Command(), default);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.conflict.service_name_taken", error.Code);
        Assert.Equal(inactive.Id, error.Data[CatalogException.ExistingServiceIdDataKey]);
        Assert.Contains("Reactivate", error.Message);
        Assert.Equal(1, transactions.Rollbacks);
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public async Task With_100_services_returns_limit_reached_without_saving()
    {
        services.Existing = Service.MaxPerBusiness;

        var result = await CreateHandler().Handle(Command(), default);

        Assert.Same(CatalogErrors.ServiceLimitReached, result.Exception);
        Assert.Equal("catalog.conflict.service_limit_reached", ((CatalogException)result.Exception!).Code);
        AssertNothingSaved();
        Assert.Equal("limit_reached", Outcome());
    }

    [Fact]
    public async Task With_99_services_the_100th_is_accepted()
    {
        services.Existing = Service.MaxPerBusiness - 1;

        var result = await CreateHandler().Handle(Command(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Locks_the_business_inside_the_transaction_before_counting_and_inserting()
    {
        await CreateHandler().Handle(Command(), default);

        Assert.Equal(["begin", "lock", "count", "add", "commit"], calls);
    }

    [Fact]
    public async Task Other_save_failures_are_returned_without_touching_the_counter()
    {
        var failure = new InvalidOperationException("db down");
        unitOfWork.Outcome = Result.Error(failure);

        var result = await CreateHandler().Handle(Command(), default);

        Assert.Same(failure, result.Exception);
        Assert.Equal(0, transactions.Commits);
        Assert.Empty(counter.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Counter_tags_never_carry_the_name()
    {
        await CreateHandler().Handle(Command(SecretName), default);

        var tags = Assert.Single(counter.GetMeasurementSnapshot()).Tags;
        Assert.Equal(["outcome"], tags.Keys);
        Assert.DoesNotContain(tags.Values, value => $"{value}".Contains("Secreto"));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("invalid")]
    [InlineData("duplicate")]
    [InlineData("limit_reached")]
    [InlineData("not_found")]
    public async Task Logs_carry_ids_only_and_never_the_name(string scenario)
    {
        var command = Command(SecretName);
        switch (scenario)
        {
            case "invalid":
                command = Command(SecretName, duration: 7);
                break;
            case "duplicate":
                unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);
                break;
            case "limit_reached":
                services.Existing = Service.MaxPerBusiness;
                break;
            case "not_found":
                command = Command(SecretName, businessId: Guid.NewGuid());
                break;
        }

        await CreateHandler().Handle(command, default);

        var output = logs.All();
        Assert.NotEmpty(output);
        Assert.Contains(command.BusinessId.ToString(), output);
        Assert.DoesNotContain("Secreto", output);
    }

    [Fact]
    public void Command_to_string_does_not_expose_the_name()
    {
        var text = Command(SecretName).ToString();

        Assert.DoesNotContain("Secreto", text);
        Assert.Contains(OwnerId.ToString(), text);
    }

    [Fact]
    public async Task Work_run_twice_after_a_rolled_back_attempt_adds_one_service_with_a_fresh_id_and_counts_once()
    {
        var rolledBack = new List<Guid>();
        transactions.Attempts = 2;
        transactions.OnRollback = () =>
        {
            rolledBack.AddRange(services.Added.Select(added => added.Id));
            services.Added.Clear();
        };

        var result = await CreateHandler().Handle(Command(), default);

        Assert.True(result.TryGetValue(out var addedService));
        var service = Assert.Single(services.Added);
        Assert.Equal(service.Id, addedService.Id);
        Assert.NotEqual(Assert.Single(rolledBack), addedService.Id);
        Assert.Equal(2, unitOfWork.SaveCalls);
        Assert.Equal(1, transactions.Commits);
        Assert.Equal(1, transactions.Rollbacks);
        Assert.Equal("success", Outcome());
        Assert.Single(logs.All().Split('\n'), line => line.Contains("added to business"));
    }

    [Fact]
    public async Task Commit_with_unknown_outcome_that_is_verified_returns_the_same_service_and_counts_once()
    {
        transactions.CommitUnknown = true;

        var result = await CreateHandler().Handle(Command(), default);

        Assert.True(result.TryGetValue(out var addedService));
        var verified = Assert.IsType<AddedService>(Assert.Single(transactions.VerifiedWith));
        Assert.Equal(addedService.Id, verified.Id);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(1, transactions.Begun);
        Assert.Equal(1, transactions.Commits);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Commit_with_unknown_outcome_that_is_not_found_runs_again_with_a_fresh_id_and_counts_once()
    {
        var lost = new List<Guid>();
        transactions.CommitUnknown = true;
        transactions.OnCommitUnknown = () =>
        {
            lost.AddRange(services.Added.Select(added => added.Id));
            services.Added.Clear();
        };

        var result = await CreateHandler().Handle(Command(), default);

        Assert.True(result.TryGetValue(out var addedService));
        var verified = Assert.IsType<AddedService>(Assert.Single(transactions.VerifiedWith));
        Assert.Equal(Assert.Single(lost), verified.Id);
        Assert.NotEqual(verified.Id, addedService.Id);
        Assert.Equal(addedService.Id, Assert.Single(services.Added).Id);
        Assert.Equal(2, unitOfWork.SaveCalls);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task The_module_registration_wires_the_handler_through_mediator()
    {
        var collection = new ServiceCollection();
        collection.AddLogging().AddMetrics();
        collection.AddCatalogApplication();
        collection.AddSingleton<IBusinessRepository>(businesses);
        collection.AddSingleton<IServiceRepository>(services);
        collection.AddSingleton<ICatalogUnitOfWork>(unitOfWork);
        collection.AddSingleton<ICatalogTransactions>(transactions);
        await using var provider = collection.BuildServiceProvider();

        var result = await provider.GetRequiredService<MediatR.IMediator>().Send(Command());

        Assert.True(result.IsSuccess);
    }

    private void AssertNothingSaved()
    {
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal(0, transactions.Commits);
        Assert.Empty(services.Added);
    }

    private sealed class FakeBusinessRepository(Business business, List<string> calls) : IBusinessRepository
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

    private sealed class FakeServiceRepository(List<string> calls) : IServiceRepository
    {
        public List<Service> Added { get; } = [];

        public int Existing { get; set; }

        public void Add(Service service)
        {
            calls.Add("add");
            Added.Add(service);
        }

        public Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Added.FirstOrDefault(service => service.Id == id));

        public Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Service>>(Added);

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken)
        {
            calls.Add("count");
            return Task.FromResult(Existing + Added.Count);
        }

        public Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken) =>
            Task.FromResult(ExistingByName ?? Added.FirstOrDefault(service => service.Name == name));

        public Service? ExistingByName { get; set; }
    }

    private sealed class FakeUnitOfWork(FakeServiceRepository repository) : ICatalogUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Result Outcome { get; set; } = Result.Success();

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            Assert.Single(repository.Added);
            return Task.FromResult(Outcome);
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> entries = [];

        public ILogger CreateLogger(string categoryName) => new Logger(entries);

        public void Dispose()
        {
        }

        public string All() => string.Join('\n', entries);

        private sealed class Logger(List<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var fields = state is IEnumerable<KeyValuePair<string, object?>> pairs
                    ? string.Join(';', pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                    : string.Empty;
                entries.Add($"{logLevel} {formatter(state, exception)} {fields} {exception}");
            }
        }
    }
}

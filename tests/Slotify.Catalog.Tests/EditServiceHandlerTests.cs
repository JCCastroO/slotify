using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class EditServiceHandlerTests
{
    private const string SecretName = "Corte Secreto";

    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Service service;
    private readonly FakeServices services;
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly CapturingLogger logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public EditServiceHandlerTests()
    {
        service = Service.Create(business.Id, "Corte", 30, 5000).TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        services = new FakeServices(service);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ServicesEditedName);
    }

    private EditServiceHandler CreateHandler() => new(
        new FakeBusinesses(business),
        services,
        unitOfWork,
        new CatalogMetrics(meterFactory),
        logs);

    private EditService Command(string? name = "Barba", int duration = 45, int price = 7550, Guid? ownerId = null, Guid? businessId = null, Guid? serviceId = null) =>
        new(ownerId ?? OwnerId, businessId ?? business.Id, serviceId ?? service.Id, name, duration, price);

    private string Outcome()
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        return (string)tag.Value!;
    }

    [Fact]
    public async Task Success_changes_the_service_through_the_aggregate_saves_once_and_counts()
    {
        var result = await CreateHandler().Handle(Command("  Barba  "), default);

        Assert.True(result.TryGetValue(out var edited));
        Assert.Equal(service.Id, edited.Id);
        Assert.Equal(business.Id, edited.BusinessId);
        Assert.Equal("Barba", edited.Name);
        Assert.Equal(45, edited.DurationMinutes);
        Assert.Equal(7550, edited.PriceInCents);
        Assert.Equal("BRL", edited.Currency);
        Assert.True(edited.IsActive);
        Assert.Equal("Barba", service.Name.Value);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Editing_an_inactive_service_keeps_it_inactive()
    {
        service.Deactivate();

        var result = await CreateHandler().Handle(Command(), default);

        Assert.True(result.TryGetValue(out var edited));
        Assert.False(edited.IsActive);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Unknown_business_returns_business_not_found_without_saving()
    {
        var result = await CreateHandler().Handle(Command(businessId: Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        Assert.Equal("catalog.not_found.business", ((CatalogException)result.Exception!).Code);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Business_of_another_owner_returns_the_same_not_found()
    {
        var result = await CreateHandler().Handle(Command(ownerId: Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.BusinessNotFound, result.Exception);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Unknown_service_returns_service_not_found_without_saving()
    {
        var result = await CreateHandler().Handle(Command(serviceId: Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.ServiceNotFound, result.Exception);
        Assert.Equal("catalog.not_found.service", ((CatalogException)result.Exception!).Code);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Service_of_another_business_returns_service_not_found()
    {
        var other = Service.Create(Guid.NewGuid(), "Outro", 30, 1000).TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        services.Add(other);

        var result = await CreateHandler().Handle(Command(serviceId: other.Id), default);

        Assert.Same(CatalogErrors.ServiceNotFound, result.Exception);
        Assert.Equal("Outro", other.Name.Value);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Invalid_input_returns_every_field_error_at_once_and_leaves_the_service_unchanged()
    {
        var result = await CreateHandler().Handle(Command(name: "", duration: 7, price: -1), default);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.service_invalid", error.Code);
        var fields = (Dictionary<string, string[]>)error.Data[CatalogException.FieldErrorsDataKey]!;
        Assert.Equal(["durationMinutes", "name", "priceInCents"], fields.Keys.Order());
        Assert.Equal("Corte", service.Name.Value);
        Assert.Equal(30, service.Duration.Minutes);
        Assert.Equal(5000, service.Price.InCents);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("invalid", Outcome());
    }

    [Fact]
    public async Task Name_taken_by_an_active_service_returns_the_plain_error_without_an_id()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);
        services.Add(NewService("Barba", active: true));

        var result = await CreateHandler().Handle(Command(), default);

        Assert.Same(CatalogErrors.ServiceNameTaken, result.Exception);
        Assert.False(result.Exception!.Data.Contains(CatalogException.ExistingServiceIdDataKey));
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public async Task Name_taken_by_an_inactive_service_carries_its_id_and_suggests_reactivating_or_renaming()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);
        var inactive = NewService("Barba", active: false);
        services.Add(inactive);

        var result = await CreateHandler().Handle(Command(), default);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.conflict.service_name_taken", error.Code);
        Assert.Equal(inactive.Id, error.Data[CatalogException.ExistingServiceIdDataKey]);
        Assert.Contains("Reactivate", error.Message);
        Assert.Contains("rename", error.Message);
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public async Task Other_save_failures_are_returned_without_touching_the_counter()
    {
        var failure = new InvalidOperationException("db down");
        unitOfWork.Outcome = Result.Error(failure);

        var result = await CreateHandler().Handle(Command(), default);

        Assert.Same(failure, result.Exception);
        Assert.Empty(counter.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Counter_tags_never_carry_the_name_or_the_price()
    {
        await CreateHandler().Handle(Command(SecretName, price: 987654), default);

        var tags = Assert.Single(counter.GetMeasurementSnapshot()).Tags;
        Assert.Equal(["outcome"], tags.Keys);
        Assert.DoesNotContain(tags.Values, value => $"{value}".Contains("Secreto") || $"{value}".Contains("987654"));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("invalid")]
    [InlineData("duplicate")]
    [InlineData("business_not_found")]
    [InlineData("service_not_found")]
    public async Task Logs_carry_ids_only_and_never_the_name_or_the_price(string scenario)
    {
        var command = Command(SecretName, price: 987654);
        switch (scenario)
        {
            case "invalid":
                command = Command(SecretName, duration: 7, price: 987654);
                break;
            case "duplicate":
                unitOfWork.Outcome = Result.Error(CatalogErrors.ServiceNameTaken);
                break;
            case "business_not_found":
                command = Command(SecretName, price: 987654, businessId: Guid.NewGuid());
                break;
            case "service_not_found":
                command = Command(SecretName, price: 987654, serviceId: Guid.NewGuid());
                break;
        }

        await CreateHandler().Handle(command, default);

        var output = logs.All();
        Assert.NotEmpty(output);
        Assert.DoesNotContain("Secreto", output);
        Assert.DoesNotContain("987654", output);
    }

    [Fact]
    public void Command_to_string_does_not_expose_the_name_or_the_price()
    {
        var text = Command(SecretName, price: 987654).ToString();

        Assert.DoesNotContain("Secreto", text);
        Assert.DoesNotContain("987654", text);
        Assert.Contains(service.Id.ToString(), text);
    }

    [Fact]
    public async Task The_module_registration_wires_the_handler_through_mediator()
    {
        var collection = new ServiceCollection();
        collection.AddLogging().AddMetrics();
        collection.AddCatalogApplication();
        collection.AddSingleton<IBusinessRepository>(new FakeBusinesses(business));
        collection.AddSingleton<IServiceRepository>(services);
        collection.AddSingleton<ICatalogUnitOfWork>(unitOfWork);
        collection.AddSingleton<ICatalogTransactions>(new NoTransactions());
        await using var provider = collection.BuildServiceProvider();

        var result = await provider.GetRequiredService<MediatR.IMediator>().Send(Command());

        Assert.True(result.IsSuccess);
    }

    private Service NewService(string name, bool active)
    {
        var created = Service.Create(business.Id, name, 30, 1000).TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        if (!active)
        {
            created.Deactivate();
        }

        return created;
    }

    private sealed class FakeBusinesses(Business business) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Editing must not lock the business.");
    }

    private sealed class FakeServices : IServiceRepository
    {
        private readonly List<Service> items = [];

        public FakeServices(Service first) => items.Add(first);

        public void Add(Service service) => items.Add(service);

        public Task<Service?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(service => service.Id == id));

        public Task<IReadOnlyList<Service>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Service?> FindByNameAsync(Guid businessId, ServiceName name, CancellationToken cancellationToken) =>
            Task.FromResult(items.LastOrDefault(service => service.BusinessId == businessId && service.Name == name));
    }

    private sealed class FakeUnitOfWork : ICatalogUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Result Outcome { get; set; } = Result.Success();

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            return Task.FromResult(Outcome);
        }
    }

    private sealed class NoTransactions : ICatalogTransactions
    {
        public Task<ICatalogTransaction> BeginAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class CapturingLogger : ILogger<EditServiceHandler>
    {
        private readonly List<string> entries = [];

        public string All() => string.Join('\n', entries);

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

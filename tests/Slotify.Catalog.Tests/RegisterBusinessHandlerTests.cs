using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class RegisterBusinessHandlerTests
{
    private const string SecretName = "Barbearia Do Zé Secreto";

    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly FakeBusinessRepository repository = new();
    private readonly FakeUnitOfWork unitOfWork;
    private readonly FakeCatalogTransactions transactions = new([]);
    private readonly CapturingLoggerProvider logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public RegisterBusinessHandlerTests()
    {
        unitOfWork = new FakeUnitOfWork(repository);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.BusinessesRegisteredName);
    }

    private RegisterBusinessHandler CreateHandler() => new(
        repository,
        unitOfWork,
        transactions,
        new CatalogMetrics(meterFactory),
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<RegisterBusinessHandler>());

    private string Outcome()
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        return (string)tag.Value!;
    }

    [Fact]
    public async Task Success_adds_the_business_saves_once_and_returns_id_name_and_time_zone()
    {
        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, "  Barbearia Central ", "America/Sao_Paulo"), default);

        Assert.True(result.TryGetValue(out var registered));
        var business = Assert.Single(repository.Added);
        Assert.Equal(business.Id, registered.Id);
        Assert.Equal("Barbearia Central", registered.Name);
        Assert.Equal("America/Sao_Paulo", registered.TimeZone);
        Assert.Equal(OwnerId, business.OwnerId);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(1, unitOfWork.AddedWhenSaved);
        Assert.Equal("success", Outcome());
    }

    [Theory]
    [InlineData(null, "America/Sao_Paulo")]
    [InlineData("", "America/Sao_Paulo")]
    [InlineData("Barbearia", "E. South America Standard Time")]
    [InlineData("Barbearia", null)]
    public async Task Invalid_input_returns_the_validation_code_without_saving(string? name, string? timeZone)
    {
        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, name, timeZone), default);

        Assert.False(result.IsSuccess);
        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.business_invalid", error.Code);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Empty(repository.Added);
        Assert.Equal("invalid", Outcome());
    }

    [Fact]
    public async Task Invalid_name_and_time_zone_are_reported_together()
    {
        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, "", "nope"), default);

        var error = Assert.IsType<CatalogException>(result.Exception);
        var fields = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string[]>>(error.Data[CatalogException.FieldErrorsDataKey]);
        Assert.Equal(["name", "timeZone"], fields.Keys.Order());
    }

    [Fact]
    public async Task Duplicate_name_from_the_unit_of_work_returns_name_taken_after_a_single_save()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.BusinessNameTaken);

        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, "Barbearia", "UTC"), default);

        Assert.False(result.IsSuccess);
        Assert.Same(CatalogErrors.BusinessNameTaken, result.Exception);
        Assert.Equal("catalog.conflict.business_name_taken", ((CatalogException)result.Exception!).Code);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public async Task Other_save_failures_are_returned_without_touching_the_counter()
    {
        var failure = new InvalidOperationException("db down");
        unitOfWork.Outcome = Result.Error(failure);

        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, "Barbearia", "UTC"), default);

        Assert.Same(failure, result.Exception);
        Assert.Empty(counter.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Counter_tags_never_carry_the_name_or_the_owner()
    {
        await CreateHandler().Handle(new RegisterBusiness(OwnerId, SecretName, "UTC"), default);

        var tags = Assert.Single(counter.GetMeasurementSnapshot()).Tags;
        Assert.Equal(["outcome"], tags.Keys);
        Assert.DoesNotContain(tags.Values, value => $"{value}".Contains("Secreto") || $"{value}".Contains(OwnerId.ToString()));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("invalid")]
    [InlineData("duplicate")]
    public async Task Logs_carry_ids_only_and_never_the_name_or_the_time_zone_input(string scenario)
    {
        const string zoneInput = "Mars/Olympus_Mons";
        var name = SecretName;
        var zone = "America/Sao_Paulo";
        if (scenario == "invalid")
        {
            zone = zoneInput;
        }

        if (scenario == "duplicate")
        {
            unitOfWork.Outcome = Result.Error(CatalogErrors.BusinessNameTaken);
        }

        await CreateHandler().Handle(new RegisterBusiness(OwnerId, name, zone), default);

        var output = logs.All();
        Assert.Contains(OwnerId.ToString(), output);
        Assert.DoesNotContain("Secreto", output);
        Assert.DoesNotContain(zoneInput, output);
        Assert.DoesNotContain("America/Sao_Paulo", output);
    }

    [Fact]
    public async Task A_retried_attempt_records_the_metric_once()
    {
        transactions.Attempts = 2;

        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, "Barbearia", "UTC"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, transactions.Begun);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task A_commit_with_unknown_outcome_is_verified_by_the_business_id_and_records_the_metric_once()
    {
        transactions.CommitUnknown = true;

        var result = await CreateHandler().Handle(new RegisterBusiness(OwnerId, "Barbearia", "UTC"), default);

        Assert.True(result.TryGetValue(out var registered));
        var verified = Assert.IsType<RegisteredBusiness>(Assert.Single(transactions.VerifiedWith));
        Assert.Equal(registered.Id, verified.Id);
        Assert.Single(repository.Added);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Business_errors_run_the_work_once()
    {
        unitOfWork.Outcome = Result.Error(CatalogErrors.BusinessNameTaken);
        transactions.Attempts = 3;

        await CreateHandler().Handle(new RegisterBusiness(OwnerId, "Barbearia", "UTC"), default);

        Assert.Equal(1, transactions.Begun);
        Assert.Equal("duplicate", Outcome());
    }

    [Fact]
    public void Command_to_string_does_not_expose_the_name_or_the_time_zone()
    {
        var text = new RegisterBusiness(OwnerId, SecretName, "America/Sao_Paulo").ToString();

        Assert.DoesNotContain("Secreto", text);
        Assert.DoesNotContain("America", text);
        Assert.Contains(OwnerId.ToString(), text);
    }

    [Fact]
    public async Task The_module_registration_wires_the_handler_through_mediator()
    {
        var services = new ServiceCollection();
        services.AddLogging().AddMetrics();
        services.AddCatalogApplication();
        services.AddSingleton<IBusinessRepository>(repository);
        services.AddSingleton<ICatalogUnitOfWork>(unitOfWork);
        services.AddSingleton<ICatalogTransactions>(transactions);
        await using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<MediatR.IMediator>()
            .Send(new RegisterBusiness(OwnerId, "Barbearia", "UTC"));

        Assert.True(result.IsSuccess);
        Assert.Single(repository.Added);
    }

    private sealed class FakeBusinessRepository : IBusinessRepository
    {
        public List<Business> Added { get; } = [];

        public void Add(Business business) => Added.Add(business);

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(Added.FirstOrDefault(business => business.Id == id));

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            Task.FromResult(Added.FirstOrDefault(business => business.Id == id && business.OwnerId == ownerId));
    }

    private sealed class FakeUnitOfWork(FakeBusinessRepository repository) : ICatalogUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public int AddedWhenSaved { get; private set; }

        public Result Outcome { get; set; } = Result.Success();

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            AddedWhenSaved = repository.Added.Count;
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

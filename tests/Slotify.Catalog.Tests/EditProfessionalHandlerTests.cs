using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class EditProfessionalHandlerTests
{
    private const string SecretName = "Fulano Secreto";

    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Professional professional;
    private readonly FakeProfessionals professionals;
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly CapturingLogger logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;

    public EditProfessionalHandlerTests()
    {
        professional = Professional.Register(business.Id, "Antigo Nome").TryGetValue(out var created)
            ? created
            : throw new InvalidOperationException();
        professionals = new FakeProfessionals(professional);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.ProfessionalsEditedName);
    }

    private EditProfessionalHandler CreateHandler() => new(
        new FakeBusinesses(business),
        professionals,
        unitOfWork,
        new CatalogMetrics(meterFactory),
        logs);

    private EditProfessional Command(string? name = "Novo Nome", Guid? ownerId = null, Guid? businessId = null, Guid? professionalId = null) =>
        new(ownerId ?? OwnerId, businessId ?? business.Id, professionalId ?? professional.Id, name);

    private string Outcome()
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        return (string)tag.Value!;
    }

    [Fact]
    public async Task Success_renames_through_the_aggregate_saves_once_and_counts()
    {
        var result = await CreateHandler().Handle(Command("  Novo Nome  "), default);

        Assert.True(result.TryGetValue(out var edited));
        Assert.Equal(professional.Id, edited.Id);
        Assert.Equal(business.Id, edited.BusinessId);
        Assert.Equal("Novo Nome", edited.Name);
        Assert.True(edited.IsActive);
        Assert.Empty(edited.ServiceIds);
        Assert.Equal("Novo Nome", professional.Name.Value);
        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal("success", Outcome());
    }

    [Fact]
    public async Task Renaming_an_inactive_professional_keeps_it_inactive()
    {
        professional.Deactivate();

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
        Assert.Equal("Antigo Nome", professional.Name.Value);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Unknown_professional_returns_professional_not_found_without_saving()
    {
        var result = await CreateHandler().Handle(Command(professionalId: Guid.NewGuid()), default);

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        Assert.Equal("catalog.not_found.professional", ((CatalogException)result.Exception!).Code);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Fact]
    public async Task Professional_of_another_business_returns_professional_not_found()
    {
        var other = Professional.Register(Guid.NewGuid(), "Outro").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        professionals.Add(other);

        var result = await CreateHandler().Handle(Command(professionalId: other.Id), default);

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        Assert.Equal("Outro", other.Name.Value);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("not_found", Outcome());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Invalid_name_returns_the_field_error_and_leaves_the_professional_unchanged(string? name)
    {
        var result = await CreateHandler().Handle(Command(name), default);

        var error = Assert.IsType<CatalogException>(result.Exception);
        Assert.Equal("catalog.validation.professional_invalid", error.Code);
        var fields = (Dictionary<string, string[]>)error.Data[CatalogException.FieldErrorsDataKey]!;
        Assert.Equal(["name"], fields.Keys);
        Assert.Equal("Antigo Nome", professional.Name.Value);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal("invalid", Outcome());
    }

    [Fact]
    public async Task Save_failures_are_returned_without_touching_the_counter()
    {
        var failure = new InvalidOperationException("db down");
        unitOfWork.Outcome = Result.Error(failure);

        var result = await CreateHandler().Handle(Command(), default);

        Assert.Same(failure, result.Exception);
        Assert.Empty(counter.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task Counter_tags_never_carry_the_name()
    {
        await CreateHandler().Handle(Command(SecretName), default);

        var tags = Assert.Single(counter.GetMeasurementSnapshot()).Tags;
        Assert.Equal(["outcome"], tags.Keys);
        Assert.DoesNotContain(tags.Values, value => $"{value}".Contains("Secreto") || $"{value}".Contains("Antigo"));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("invalid")]
    [InlineData("business_not_found")]
    [InlineData("professional_not_found")]
    public async Task Logs_carry_ids_only_and_never_the_old_or_new_name(string scenario)
    {
        var command = scenario switch
        {
            "invalid" => Command("  "),
            "business_not_found" => Command(SecretName, businessId: Guid.NewGuid()),
            "professional_not_found" => Command(SecretName, professionalId: Guid.NewGuid()),
            _ => Command(SecretName),
        };

        await CreateHandler().Handle(command, default);

        var output = logs.All();
        Assert.NotEmpty(output);
        Assert.DoesNotContain("Secreto", output);
        Assert.DoesNotContain("Antigo", output);
    }

    [Fact]
    public void Command_to_string_does_not_expose_the_name()
    {
        var text = Command(SecretName).ToString();

        Assert.DoesNotContain("Secreto", text);
        Assert.Contains(professional.Id.ToString(), text);
    }

    [Fact]
    public async Task The_module_registration_wires_the_handler_through_mediator()
    {
        var collection = new ServiceCollection();
        collection.AddLogging().AddMetrics();
        collection.AddCatalogApplication();
        collection.AddSingleton<IBusinessRepository>(new FakeBusinesses(business));
        collection.AddSingleton<IProfessionalRepository>(professionals);
        collection.AddSingleton<ICatalogUnitOfWork>(unitOfWork);
        collection.AddSingleton<ICatalogTransactions>(new NoTransactions());
        await using var provider = collection.BuildServiceProvider();

        var result = await provider.GetRequiredService<MediatR.IMediator>().Send(Command());

        Assert.True(result.IsSuccess);
    }

    private sealed class FakeBusinesses(Business business) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Editing must not lock the business.");
    }

    private sealed class FakeProfessionals : IProfessionalRepository
    {
        private readonly List<Professional> items = [];

        public FakeProfessionals(Professional first) => items.Add(first);

        public void Add(Professional professional) => items.Add(professional);

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(items.FirstOrDefault(professional => professional.Id == id));

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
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

    private sealed class CapturingLogger : ILogger<EditProfessionalHandler>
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

using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using OperationResult;
using Slotify.Catalog.Application;
using Slotify.Catalog.Domain;

namespace Slotify.Catalog.Tests;

public class RemoveDayOffHandlerTests
{
    private static readonly Guid OwnerId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private readonly Business business = Business.Register(OwnerId, "Acme", "UTC").TryGetValue(out var created)
        ? created
        : throw new InvalidOperationException();

    private readonly Professional professional;
    private readonly List<string> calls = [];
    private readonly FakeDaysOff daysOff;
    private readonly FakeCatalogTransactions transactions;
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly MetricCollector<long> counter;
    private readonly Guid dayOffId = Guid.NewGuid();

    public RemoveDayOffHandlerTests()
    {
        professional = Professional.Register(business.Id, "Ana").TryGetValue(out var value)
            ? value
            : throw new InvalidOperationException();
        daysOff = new FakeDaysOff(calls, business.Id, professional.Id, dayOffId);
        transactions = new FakeCatalogTransactions(calls);
        counter = new MetricCollector<long>(meterFactory, CatalogMetrics.MeterName, CatalogMetrics.DaysOffRemovalsName);
    }

    private Task<Result> Remove(Guid? ownerId = null, Guid? businessId = null, Guid? professionalId = null, Guid? id = null) =>
        new RemoveDayOffHandler(
            new FakeBusinesses(business),
            new FakeProfessionals(business, professional),
            daysOff,
            transactions,
            new CatalogMetrics(meterFactory),
            NullLogger<RemoveDayOffHandler>.Instance)
            .Handle(new RemoveDayOff(ownerId ?? OwnerId, businessId ?? business.Id, professionalId ?? professional.Id, id ?? dayOffId), default);

    private void AssertCounted(string outcome)
    {
        var measurement = Assert.Single(counter.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        var tag = Assert.Single(measurement.Tags);
        Assert.Equal("outcome", tag.Key);
        Assert.Equal(outcome, tag.Value);
    }

    [Fact]
    public async Task An_existing_day_off_is_removed_inside_the_transaction_without_locking_and_counts_success()
    {
        var result = await Remove();

        Assert.True(result.IsSuccess);
        Assert.Equal(["begin", "remove", "commit"], calls);
        Assert.Equal((business.Id, professional.Id, dayOffId), daysOff.LastRemove);
        AssertCounted("success");
    }

    [Fact]
    public async Task A_repeated_delete_gets_day_off_not_found_and_rolls_back()
    {
        await Remove();
        var repeated = await Remove();

        Assert.Same(CatalogErrors.DayOffNotFound, repeated.Exception);
        Assert.Equal("rollback", calls[^1]);
        Assert.Equal(["success", "not_found"], counter.GetMeasurementSnapshot().Select(m => (string)m.Tags["outcome"]!));
    }

    [Fact]
    public async Task A_day_off_of_another_professional_or_business_gets_day_off_not_found()
    {
        var otherProfessional = Professional.Register(business.Id, "Bia").TryGetValue(out var other)
            ? other
            : throw new InvalidOperationException();
        var foreignProfessional = await new RemoveDayOffHandler(
            new FakeBusinesses(business),
            new FakeProfessionals(business, otherProfessional),
            daysOff,
            transactions,
            new CatalogMetrics(meterFactory),
            NullLogger<RemoveDayOffHandler>.Instance)
            .Handle(new RemoveDayOff(OwnerId, business.Id, otherProfessional.Id, dayOffId), default);

        Assert.Same(CatalogErrors.DayOffNotFound, foreignProfessional.Exception);
        Assert.True(daysOff.Exists);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_unknown_day_off_id_gets_day_off_not_found()
    {
        var result = await Remove(id: Guid.NewGuid());

        Assert.Same(CatalogErrors.DayOffNotFound, result.Exception);
        Assert.True(daysOff.Exists);
    }

    [Fact]
    public async Task A_foreign_owner_or_unknown_business_gets_business_not_found_without_deleting()
    {
        var foreign = await Remove(ownerId: Guid.NewGuid());
        var unknown = await Remove(businessId: Guid.NewGuid());

        Assert.Same(CatalogErrors.BusinessNotFound, foreign.Exception);
        Assert.Same(CatalogErrors.BusinessNotFound, unknown.Exception);
        Assert.DoesNotContain("remove", calls);
        Assert.Equal(2, counter.GetMeasurementSnapshot().Count);
        Assert.All(counter.GetMeasurementSnapshot(), m => Assert.Equal("not_found", m.Tags["outcome"]));
    }

    [Fact]
    public async Task An_unknown_professional_gets_professional_not_found_without_deleting()
    {
        var result = await Remove(professionalId: Guid.NewGuid());

        Assert.Same(CatalogErrors.ProfessionalNotFound, result.Exception);
        Assert.DoesNotContain("remove", calls);
        AssertCounted("not_found");
    }

    [Fact]
    public async Task An_unknown_commit_outcome_after_a_delete_is_verified_by_the_row_being_gone_and_returns_success()
    {
        transactions.CommitUnknown = true;
        transactions.CommitUnknownPersisted = true;

        var result = await Remove();

        Assert.True(result.IsSuccess);
        Assert.Equal(dayOffId, Assert.Single(transactions.VerifiedWith.Cast<Guid>()));
        Assert.Equal(1, transactions.Begun);
        AssertCounted("success");
    }

    [Fact]
    public async Task A_retried_transaction_counts_once()
    {
        transactions.Attempts = 2;
        transactions.OnRollback = daysOff.Restore;

        var result = await Remove();

        Assert.True(result.IsSuccess);
        Assert.Equal(2, transactions.Begun);
        AssertCounted("success");
    }

    private sealed class FakeBusinesses(Business business) : IBusinessRepository
    {
        public void Add(Business item) => throw new NotSupportedException();

        public Task<Business?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Business?>(business.Id == id ? business : null);

        public Task<Business?> GetOwnedForUpdateAsync(Guid id, Guid ownerId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProfessionals(Business business, Professional professional) : IProfessionalRepository
    {
        public void Add(Professional item) => throw new NotSupportedException();

        public Task<Professional?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult<Professional?>(professional.Id == id && professional.BusinessId == business.Id ? professional : null);

        public Task<Professional?> GetForUpdateAsync(Guid businessId, Guid professionalId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Professional>> ListByBusinessAsync(Guid businessId, bool? isActive, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> CountActiveByBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FakeDaysOff(List<string> calls, Guid businessId, Guid professionalId, Guid id) : IDayOffRepository
    {
        public bool Exists { get; private set; } = true;

        public void Restore() => Exists = true;

        public (Guid BusinessId, Guid ProfessionalId, Guid Id)? LastRemove { get; private set; }

        public void Add(DayOff dayOff) => throw new NotSupportedException();

        public Task<IReadOnlyList<DayOff>> ListAsync(Guid businessId, Guid professionalId, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> RemoveAsync(Guid targetBusinessId, Guid targetProfessionalId, Guid targetId, CancellationToken cancellationToken)
        {
            calls.Add("remove");
            LastRemove = (targetBusinessId, targetProfessionalId, targetId);
            var match = Exists && targetBusinessId == businessId && targetProfessionalId == professionalId && targetId == id;
            if (match)
            {
                Exists = false;
            }

            return Task.FromResult(match);
        }

        public Task<bool> ExistsAsync(Guid targetId, CancellationToken cancellationToken) => Task.FromResult(Exists && targetId == id);
    }
}

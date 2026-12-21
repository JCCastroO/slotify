using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class AddOwnRoleHandlerTests
{
    private readonly FakeUsers users = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly CapturingLoggerProvider logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
    private readonly User user = User.Register(NewEmail(), "hash");

    public AddOwnRoleHandlerTests() => users.Current = user;

    private static Email NewEmail() => Email.Create("ana@example.com").TryGetValue(out var email) ? email : throw new InvalidOperationException();

    private AddOwnRoleHandler CreateHandler() => new(
        users,
        unitOfWork,
        new IdentityMetrics(meterFactory),
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<AddOwnRoleHandler>());

    [Theory]
    [InlineData("owner")]
    [InlineData("professional")]
    public async Task A_new_role_is_added_saved_once_and_returned_with_the_existing_roles(string role)
    {
        var result = await CreateHandler().Handle(new AddOwnRole(user.Id, role), default);

        Assert.True(result.TryGetValue(out var roles));
        Assert.Equal(["client", role], roles.Roles.Order());
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    [Theory]
    [InlineData("client")]
    [InlineData("owner")]
    public async Task A_role_already_held_is_success_without_saving(string role)
    {
        user.AddRole(Role.Owner);

        var result = await CreateHandler().Handle(new AddOwnRole(user.Id, role), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("Owner")]
    [InlineData("")]
    [InlineData(null)]
    public async Task An_unknown_role_returns_unknown_role_without_loading_or_saving(string? role)
    {
        var result = await CreateHandler().Handle(new AddOwnRole(user.Id, role), default);

        Assert.Same(IdentityErrors.UnknownRole, result.Exception);
        Assert.Equal("identity.validation.unknown_role", IdentityErrors.UnknownRole.Code);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Equal(0, users.Loads);
    }

    [Fact]
    public async Task A_missing_user_returns_user_not_found()
    {
        users.Current = null;

        var result = await CreateHandler().Handle(new AddOwnRole(Guid.NewGuid(), "owner"), default);

        Assert.Same(IdentityErrors.UserNotFound, result.Exception);
    }

    [Fact]
    public async Task Losing_a_race_is_success_lists_the_roles_committed_by_the_winner_and_counts_already_held()
    {
        using var listener = new RoleGrantListener(meterFactory);
        var committed = User.Register(NewEmail(), "hash");
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(committed, user.Id);
        committed.AddRole(Role.Owner);
        committed.AddRole(Role.Professional);
        unitOfWork.Outcome = Result.Error(IdentityErrors.RoleAlreadyHeld);
        unitOfWork.OnSave = () => users.Current = committed;

        var result = await CreateHandler().Handle(new AddOwnRole(user.Id, "owner"), default);

        Assert.True(result.TryGetValue(out var roles));
        Assert.Equal(["client", "owner", "professional"], roles.Roles.Order());
        Assert.Equal([("owner", "already_held")], listener.Grants);
    }

    [Fact]
    public async Task Other_save_failures_are_returned_and_not_counted()
    {
        using var listener = new RoleGrantListener(meterFactory);
        var other = new IdentityException("identity.unexpected.other", "boom");
        unitOfWork.Outcome = Result.Error(other);

        var result = await CreateHandler().Handle(new AddOwnRole(user.Id, "owner"), default);

        Assert.Same(other, result.Exception);
        Assert.Empty(listener.Grants);
    }

    [Fact]
    public async Task Counter_is_tagged_by_role_and_granted_or_already_held()
    {
        using var listener = new RoleGrantListener(meterFactory);

        await CreateHandler().Handle(new AddOwnRole(user.Id, "owner"), default);
        await CreateHandler().Handle(new AddOwnRole(user.Id, "owner"), default);
        await CreateHandler().Handle(new AddOwnRole(user.Id, "client"), default);
        await CreateHandler().Handle(new AddOwnRole(user.Id, "bogus"), default);

        Assert.Equal([("owner", "granted"), ("owner", "already_held"), ("client", "already_held")], listener.Grants);
    }

    [Fact]
    public async Task Log_has_the_user_id_and_role_and_no_email()
    {
        await CreateHandler().Handle(new AddOwnRole(user.Id, "owner"), default);

        var text = logs.All();
        Assert.Contains(user.Id.ToString(), text);
        Assert.Contains("owner", text);
        Assert.DoesNotContain("ana", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.com", text, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RoleGrantListener : IDisposable
    {
        private readonly MeterListener listener = new();

        public RoleGrantListener(IMeterFactory meterFactory)
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "Slotify.Identity" && ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Name == "slotify.identity.role_grants")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                var role = "";
                var outcome = "";
                foreach (var tag in tags)
                {
                    if (tag.Key == "role") role = (string)tag.Value!;
                    if (tag.Key == "outcome") outcome = (string)tag.Value!;
                }

                lock (Grants)
                {
                    Grants.Add((role, outcome));
                }
            });
            listener.Start();
        }

        public List<(string Role, string Outcome)> Grants { get; } = [];

        public void Dispose() => listener.Dispose();
    }

    private sealed class FakeUsers : IUserRepository
    {
        public User? Current { get; set; }

        public int Loads { get; private set; }

        public void Add(User user) => Current = user;

        public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            Loads++;
            return Task.FromResult(Current);
        }

        public Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken) => Task.FromResult<User?>(null);
    }

    private sealed class FakeUnitOfWork : IIdentityUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Result Outcome { get; set; } = Result.Success();

        public Action? OnSave { get; set; }

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            OnSave?.Invoke();
            return Task.FromResult(Outcome);
        }
    }
}

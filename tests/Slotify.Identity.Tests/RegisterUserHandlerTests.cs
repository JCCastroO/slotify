using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OperationResult;
using Slotify.Identity.Application;
using Slotify.Identity.Domain;

namespace Slotify.Identity.Tests;

public class RegisterUserHandlerTests
{
    private const string ValidPassword = "Tr0ub4dor&3-horse";

    private const string ValidEmail = "Ana.Silva@Example.com";

    private readonly FakeUserRepository users = new();
    private readonly FakeHasher hasher = new();
    private readonly FakeUnitOfWork unitOfWork;
    private readonly FakeTransactions transactions = new();
    private readonly CapturingLoggerProvider logs = new();
    private readonly IMeterFactory meterFactory = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    public RegisterUserHandlerTests() => unitOfWork = new FakeUnitOfWork { Users = users };

    private RegisterUserHandler CreateHandler() => new(
        users,
        hasher,
        unitOfWork,
        transactions,
        new IdentityMetrics(meterFactory),
        LoggerFactory.Create(builder => builder.AddProvider(logs)).CreateLogger<RegisterUserHandler>());

    [Fact]
    public async Task Valid_registration_creates_a_client_with_the_hashed_password_and_normalized_email()
    {
        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.True(result.TryGetValue(out var registered));
        Assert.Equal(["client"], registered.Roles);
        var user = Assert.Single(users.Added);
        Assert.Equal(registered.Id, user.Id);
        Assert.Equal("ana.silva@example.com", user.Email.Value);
        Assert.Equal("hashed:" + ValidPassword, user.PasswordHash);
        Assert.NotEqual(ValidPassword, user.PasswordHash);
        Assert.Equal([ValidPassword], hasher.Hashed);
    }

    [Fact]
    public async Task Handler_saves_exactly_once_after_adding_the_user()
    {
        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.Equal(1, unitOfWork.SaveCalls);
        Assert.Equal(1, unitOfWork.AddedWhenSaved);
    }

    [Fact]
    public async Task Duplicate_email_from_the_unit_of_work_is_returned_as_email_taken()
    {
        unitOfWork.Outcome = Result.Error(IdentityErrors.EmailTaken);

        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.False(result.IsSuccess);
        Assert.Same(IdentityErrors.EmailTaken, result.Exception);
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task Duplicate_email_runs_the_work_once_and_hashes_once()
    {
        unitOfWork.Outcome = Result.Error(IdentityErrors.EmailTaken);

        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.Equal(1, transactions.WorkRuns);
        Assert.Single(hasher.Hashed);
    }

    [Fact]
    public async Task Rerun_of_the_work_creates_a_fresh_user_without_rehashing_and_counts_one_success()
    {
        using var listener = new OutcomeListener(meterFactory);
        transactions.Runs = 2;

        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.True(result.TryGetValue(out var registered));
        Assert.Equal(2, users.Added.Count);
        Assert.NotSame(users.Added[0], users.Added[1]);
        Assert.Equal(users.Added[1].Id, registered.Id);
        Assert.Single(hasher.Hashed);
        Assert.Equal([("success", 1L)], listener.Outcomes);
    }

    [Fact]
    public async Task Verification_looks_up_the_created_user_id()
    {
        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.True(transactions.HasVerifier);
        Assert.Equal(users.Added[0].Id, users.LookedUp.Single());
    }

    [Fact]
    public async Task Invalid_email_and_short_password_are_reported_together_without_hashing_or_saving()
    {
        var result = await CreateHandler().Handle(new RegisterUser("not-an-email", "short"), default);

        var error = Assert.IsType<IdentityException>(result.Exception);
        Assert.Equal("identity.validation.registration_invalid", error.Code);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[IdentityException.FieldErrorsDataKey]);
        Assert.Equal(["email", "password"], fields.Keys.Order());
        Assert.Empty(hasher.Hashed);
        Assert.Equal(0, unitOfWork.SaveCalls);
        Assert.Empty(users.Added);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("12345678901")]
    public async Task Password_shorter_than_12_characters_is_rejected_before_hashing(string? password)
    {
        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, password), default);

        AssertOnlyField(result, "password");
        Assert.Empty(hasher.Hashed);
    }

    [Fact]
    public async Task Password_longer_than_128_characters_is_rejected_before_hashing()
    {
        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, new string('a', 129)), default);

        AssertOnlyField(result, "password");
        Assert.Empty(hasher.Hashed);
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Theory]
    [InlineData(12)]
    [InlineData(128)]
    public async Task Password_at_the_length_limits_is_accepted(int length)
    {
        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, new string('a', length)), default);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a@b")]
    public async Task Invalid_email_alone_is_reported_on_the_email_field(string? email)
    {
        var result = await CreateHandler().Handle(new RegisterUser(email, ValidPassword), default);

        AssertOnlyField(result, "email");
        Assert.Empty(hasher.Hashed);
    }

    [Fact]
    public void Command_to_string_does_not_expose_the_password_or_email()
    {
        var text = new RegisterUser(ValidEmail, ValidPassword).ToString();

        Assert.DoesNotContain(ValidPassword, text);
        Assert.DoesNotContain(ValidEmail, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Handler_logs_never_contain_the_password_or_email_on_any_path()
    {
        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);
        unitOfWork.Outcome = Result.Error(IdentityErrors.EmailTaken);
        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);
        await CreateHandler().Handle(new RegisterUser("bad-" + ValidEmail.Replace("@", ""), ValidPassword[..5]), default);

        var text = logs.All();
        Assert.NotEmpty(logs.Entries);
        Assert.DoesNotContain(ValidPassword, text);
        Assert.DoesNotContain(ValidPassword[..5], text);
        Assert.DoesNotContain("ana.silva", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example.com", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Counter_is_tagged_success_duplicate_and_invalid()
    {
        using var listener = new OutcomeListener(meterFactory);

        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);
        unitOfWork.Outcome = Result.Error(IdentityErrors.EmailTaken);
        await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);
        await CreateHandler().Handle(new RegisterUser(ValidEmail, "short"), default);

        Assert.Equal([("success", 1L), ("duplicate", 1L), ("invalid", 1L)], listener.Outcomes);
    }

    [Fact]
    public async Task Other_save_failures_are_returned_and_not_counted_as_duplicate()
    {
        using var listener = new OutcomeListener(meterFactory);
        var other = new IdentityException("identity.unexpected.other", "boom");
        unitOfWork.Outcome = Result.Error(other);

        var result = await CreateHandler().Handle(new RegisterUser(ValidEmail, ValidPassword), default);

        Assert.Same(other, result.Exception);
        Assert.Empty(listener.Outcomes);
    }

    private static void AssertOnlyField(Result<RegisteredUser> result, string field)
    {
        var error = Assert.IsType<IdentityException>(result.Exception);
        var fields = Assert.IsType<Dictionary<string, string[]>>(error.Data[IdentityException.FieldErrorsDataKey]);
        Assert.Equal([field], fields.Keys);
    }

    private sealed class FakeUserRepository : IUserRepository
    {
        public List<User> Added { get; } = [];

        public void Add(User user) => Added.Add(user);

        public List<Guid> LookedUp { get; } = [];

        public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            LookedUp.Add(id);
            return Task.FromResult<User?>(Added.FirstOrDefault(user => user.Id == id));
        }

        public Task<User?> GetByEmailAsync(Email email, CancellationToken cancellationToken) => Task.FromResult<User?>(null);
    }

    private sealed class FakeHasher : IPasswordHasher
    {
        public List<string> Hashed { get; } = [];

        public string DummyHash => "dummy";

        public bool Verify(string passwordHash, string password) => passwordHash == "hashed:" + password;

        public string Hash(string password)
        {
            Hashed.Add(password);
            return "hashed:" + password;
        }
    }

    private sealed class FakeUnitOfWork : IIdentityUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public int AddedWhenSaved { get; private set; }

        public Result Outcome { get; set; } = Result.Success();

        public FakeUserRepository? Users { get; set; }

        public Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            AddedWhenSaved = Users?.Added.Count ?? 0;
            return Task.FromResult(Outcome);
        }
    }

    private sealed class FakeTransactions : IIdentityTransactions
    {
        public int WorkRuns { get; private set; }

        public int Runs { get; set; } = 1;

        public bool HasVerifier { get; private set; }

        public async Task<Result<T>> ExecuteAsync<T>(
            Func<CancellationToken, Task<Result<T>>> work,
            Func<T, CancellationToken, Task<bool>>? verifySucceeded,
            CancellationToken cancellationToken)
        {
            Result<T> result = default;
            for (var run = 0; run < Runs; run++)
            {
                WorkRuns++;
                result = await work(cancellationToken);
                if (!result.IsSuccess)
                {
                    return result;
                }
            }

            if (verifySucceeded is not null && result.TryGetValue(out var value))
            {
                HasVerifier = true;
                await verifySucceeded(value, cancellationToken);
            }

            return result;
        }
    }
}

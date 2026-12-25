using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OperationResult;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using Slotify.Booking.Domain;

namespace Slotify.Booking.Tests;

public class ResultProblemDetailsTests
{
    private const string Rfc = "https://tools.ietf.org/html/rfc9110#section-";

    [Fact]
    public async Task Success_returns_the_value()
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping?message=hi");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Pong: hi", await response.Content.ReadFromJsonAsync<string>());
    }

    [Theory]
    [InlineData("validation", 400, "One or more validation errors occurred.", "15.5.1", "booking.validation.ping_invalid")]
    [InlineData("business", 422, "The request violates a business rule.", "15.5.21", "booking.business.ping_refused")]
    [InlineData("not_found", 404, "The resource was not found.", "15.5.5", "booking.not_found.ping_target")]
    [InlineData("conflict", 409, "The request conflicts with the current state.", "15.5.10", "booking.conflict.slot_unavailable")]
    [InlineData("unexpected", 500, "An unexpected error occurred.", "15.6.1", "booking.unexpected.ping_failed")]
    public async Task Each_category_maps_to_its_status_and_problem_fields(string fail, int status, string title, string section, string code)
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/v1/booking/ping?fail={fail}");

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(status, body.GetProperty("status").GetInt32());
        Assert.Equal(title, body.GetProperty("title").GetString());
        Assert.Equal(Rfc + section, body.GetProperty("type").GetString());
        Assert.Equal("/v1/booking/ping", body.GetProperty("instance").GetString());
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        if (fail == "validation")
        {
            Assert.Equal("The message is not valid.", body.GetProperty("errors").GetProperty("message")[0].GetString());
        }
        else
        {
            Assert.False(body.TryGetProperty("errors", out _));
        }
    }

    [Theory]
    [MemberData(nameof(ChangeRuleErrors))]
    public async Task Cancel_and_reschedule_errors_map_to_their_agreed_status(BookingException error, int status)
    {
        await using var factory = FactoryReturning(error, new CapturingLoggerProvider());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(status, (int)response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(error.Code, body.GetProperty("code").GetString());
    }

    public static TheoryData<BookingException, int> ChangeRuleErrors() => new()
    {
        { BookingErrors.ChangeWindowClosed, 422 },
        { BookingErrors.BookingAlreadyStarted, 422 },
        { BookingErrors.BookingNotActive, 409 },
    };

    [Fact]
    public async Task Unauthorized_category_maps_to_401_with_a_bearer_challenge_and_the_error_message()
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = FactoryReturning(WithCode("The email or password is incorrect.", "identity.unauthorized.invalid_credentials"), logs);
        using var client = factory.CreateClient();
        var measurements = Listen(factory);

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(["Bearer"], response.Headers.WwwAuthenticate.Select(header => header.ToString()));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(401, body.GetProperty("status").GetInt32());
        Assert.Equal("Authentication failed.", body.GetProperty("title").GetString());
        Assert.Equal(Rfc + "15.5.2", body.GetProperty("type").GetString());
        Assert.Equal("The email or password is incorrect.", body.GetProperty("detail").GetString());
        Assert.Equal("identity.unauthorized.invalid_credentials", body.GetProperty("code").GetString());
        Assert.False(body.TryGetProperty("errors", out _));
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Warning && entry.Message.Contains("identity."));
        lock (measurements)
        {
            Assert.Equal([(1L, 401, "identity.unauthorized.invalid_credentials")], measurements);
        }
    }

    [Theory]
    [InlineData(90.0, "90")]
    [InlineData(0.2, "1")]
    [InlineData(0.0, "1")]
    [InlineData(-5.0, "1")]
    [InlineData(1.2, "2")]
    [InlineData(899.5, "900")]
    public async Task Rate_limited_category_maps_to_429_with_the_waiting_time_in_whole_seconds_rounded_up(double seconds, string expected)
    {
        var error = WithCode("Too many failed attempts.", "identity.rate_limited.sign_in_blocked");
        error.Data["slotify.error.retry_after"] = TimeSpan.FromSeconds(seconds);
        var logs = new CapturingLoggerProvider();
        await using var factory = FactoryReturning(error, logs);
        using var client = factory.CreateClient();
        var measurements = Listen(factory);

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expected, Assert.Single(response.Headers.GetValues("Retry-After")));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal("Too many requests.", body.GetProperty("title").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc6585#section-4", body.GetProperty("type").GetString());
        Assert.Equal("Too many failed attempts.", body.GetProperty("detail").GetString());
        Assert.Equal("/v1/booking/ping", body.GetProperty("instance").GetString());
        Assert.Equal("identity.rate_limited.sign_in_blocked", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Warning && entry.Message.Contains("identity."));
        lock (measurements)
        {
            Assert.Equal([(1L, 429, "identity.rate_limited.sign_in_blocked")], measurements);
        }
    }

    [Theory]
    [MemberData(nameof(MissingOrInvalidWaitingTimes))]
    public async Task Rate_limited_category_without_a_usable_waiting_time_is_429_without_retry_after(bool hasData, object? value)
    {
        var error = WithCode("Too many failed attempts.", "identity.rate_limited.sign_in_blocked");
        if (hasData)
        {
            error.Data["slotify.error.retry_after"] = value;
        }

        await using var factory = FactoryReturning(error, new CapturingLoggerProvider());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.False(response.Headers.Contains("Retry-After"));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("identity.rate_limited.sign_in_blocked", body.GetProperty("code").GetString());
    }

    public static TheoryData<bool, object?> MissingOrInvalidWaitingTimes() => new()
    {
        { false, null },
        { true, "30" },
        { true, 30 },
    };

    [Fact]
    public async Task Rate_limited_category_from_any_module_is_accepted()
    {
        await using var factory = FactoryReturning(WithCode("Slow down.", "booking.rate_limited.too_many_holds"), new CapturingLoggerProvider());
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Unexpected_category_never_exposes_the_exception_message()
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping?fail=unexpected");
        var text = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("Internal ping failure details", text);
    }

    [Theory]
    [MemberData(nameof(UnknownFailures))]
    public async Task Unknown_failures_map_to_a_generic_500_with_a_warning_and_the_fallback_code(Exception error)
    {
        var logs = new CapturingLoggerProvider();
        await using var factory = FactoryReturning(error, logs);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal("api.unexpected.unknown", body.GetProperty("code").GetString());
        Assert.Equal("An unexpected error occurred.", body.GetProperty("title").GetString());
        Assert.DoesNotContain("secret", text);
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning);
    }

    public static TheoryData<Exception> UnknownFailures() =>
    [
        new InvalidOperationException("secret"),
        WithCode("secret", "garbage"),
        WithCode("secret", "booking.conflict.User Input!"),
        WithCode("secret", "booking.teapot.name"),
        WithCode("secret", "booking.unauthorised.name"),
        WithCode("secret", "other.conflict.name"),
        WithCode("secret", 42),
    ];

    [Fact]
    public async Task Failed_results_increment_the_counter_with_status_and_a_bounded_error_code()
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();
        var measurements = Listen(factory);

        await client.GetAsync("/v1/booking/ping?fail=conflict");
        await client.GetAsync("/v1/booking/ping?fail=validation");
        await client.GetAsync("/v1/booking/ping");

        lock (measurements)
        {
            Assert.Equal(2, measurements.Count);
            Assert.Contains((1L, 409, "booking.conflict.slot_unavailable"), measurements);
            Assert.Contains((1L, 400, "booking.validation.ping_invalid"), measurements);
        }
    }

    [Fact]
    public async Task Unknown_failure_uses_the_fixed_fallback_error_code_tag()
    {
        await using var factory = FactoryReturning(WithCode("user typed this", "booking.conflict.User Input!"), new CapturingLoggerProvider());
        using var client = factory.CreateClient();
        var measurements = Listen(factory);

        await client.GetAsync("/v1/booking/ping");

        lock (measurements)
        {
            Assert.Equal([(1L, 500, "api.unexpected.unknown")], measurements);
        }
    }

    [Fact]
    public async Task Well_formed_unexpected_failure_is_logged_as_an_error_with_the_exception_but_hidden_from_the_body()
    {
        var logs = new CapturingLoggerProvider();
        var error = WithCode("secret", "booking.unexpected.ping_failed");
        await using var factory = FactoryReturning(error, logs);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", text);
        Assert.Contains("booking.unexpected.ping_failed", text);
        var entry = Assert.Single(logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Same(error, entry.Error);
        Assert.Contains("booking.unexpected.ping_failed", entry.Message);
    }

    [Fact]
    public async Task Field_errors_of_the_wrong_type_are_logged_as_a_warning_and_returned_empty()
    {
        var logs = new CapturingLoggerProvider();
        var error = WithCode("invalid", "booking.validation.ping_invalid");
        error.Data["slotify.error.field_errors"] = "not a dictionary";
        await using var factory = FactoryReturning(error, logs);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(body.GetProperty("errors").EnumerateObject());
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("booking.validation.ping_invalid"));
    }

    [Fact]
    public async Task Failed_results_counter_is_exported_through_the_apps_opentelemetry_meter_provider()
    {
        var exported = new List<(string Name, int Status, string Code)>();
        var exporter = new CapturingMetricExporter(exported);
        await using var factory = ApiFactory.Create(Environments.Production)
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
                services.ConfigureOpenTelemetryMeterProvider((_, metrics) =>
                    metrics.AddReader(new BaseExportingMetricReader(exporter)))));
        using var client = factory.CreateClient();

        await client.GetAsync("/v1/booking/ping?fail=conflict");
        Assert.True(factory.Services.GetRequiredService<MeterProvider>().ForceFlush(10_000));

        lock (exported)
        {
            Assert.Contains(("slotify.api.failed_results", 409, "booking.conflict.slot_unavailable"), exported);
        }
    }

    [Fact]
    public async Task Mapping_does_not_mutate_the_shared_error_instance()
    {
        await using var factory = ApiFactory.Create(Environments.Production);
        using var client = factory.CreateClient();

        await client.GetAsync("/v1/booking/ping?fail=conflict");
        await client.GetAsync("/v1/booking/ping?fail=conflict");

        Assert.Single(BookingErrors.SlotUnavailable.Data);
    }

    [Fact]
    public void Ping_endpoint_declares_every_problem_response()
    {
        using var factory = ApiFactory.Create(Environments.Production);
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/v1/booking/ping");

        var produced = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>()
            .ToDictionary(m => m.StatusCode, m => m);

        Assert.Equal([200, 400, 404, 409, 422, 500], produced.Keys.Order());
        Assert.Equal(typeof(HttpValidationProblemDetails), produced[400].Type);
        Assert.All([404, 409, 422, 500], status =>
        {
            Assert.Equal(typeof(Microsoft.AspNetCore.Mvc.ProblemDetails), produced[status].Type);
            Assert.Contains("application/problem+json", produced[status].ContentTypes);
        });
    }

    private static Exception WithCode(string message, object code)
    {
        var error = new InvalidOperationException(message);
        error.Data["slotify.error.code"] = code;
        return error;
    }

    private static List<(long Value, int Status, string Code)> Listen(WebApplicationFactory<Program> factory)
    {
        var measurements = new List<(long, int, string)>();
        var meterFactory = factory.Services.GetRequiredService<IMeterFactory>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == "Slotify.Api" && ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Name == "slotify.api.failed_results")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            var status = 0;
            var code = "";
            foreach (var tag in tags)
            {
                if (tag.Key == "status_code") status = (int)tag.Value!;
                if (tag.Key == "error_code") code = (string)tag.Value!;
            }

            lock (measurements)
            {
                measurements.Add((value, status, code));
            }
        });
        listener.Start();
        factory.Server.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(listener.Dispose);
        return measurements;
    }

    private static WebApplicationFactory<Program> FactoryReturning(Exception error, CapturingLoggerProvider logs) =>
        ApiFactory.Create(Environments.Production).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddScoped<ISender>(_ => new FailingSender(error));
            services.AddSingleton<ILoggerProvider>(logs);
        }));

    private sealed class FailingSender(Exception error) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromResult((TResponse)(object)Result.Error<string>(error));

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.Entries)
                {
                    owner.Entries.Add((logLevel, formatter(state, exception), exception));
                }
            }
        }
    }
}

file sealed class CapturingMetricExporter(List<(string, int, string)> exported) : BaseExporter<Metric>
{
    public override ExportResult Export(in Batch<Metric> batch)
    {
        foreach (var metric in batch)
        {
            foreach (ref readonly var point in metric.GetMetricPoints())
            {
                var status = 0;
                var code = "";
                foreach (var tag in point.Tags)
                {
                    if (tag.Key == "status_code") status = Convert.ToInt32(tag.Value);
                    if (tag.Key == "error_code") code = (string)tag.Value!;
                }

                lock (exported)
                {
                    exported.Add((metric.Name, status, code));
                }
            }
        }

        return ExportResult.Success;
    }
}

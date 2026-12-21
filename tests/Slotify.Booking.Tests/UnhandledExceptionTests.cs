using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Slotify.Booking.Tests;

[Collection(PostgresCollection.Name)]
public class UnhandledExceptionTests(PostgresFixture postgres)
{
    private const string Secret = "secret-connection-string";

    public static TheoryData<string> AllEnvironments() => [Environments.Development, Environments.Staging, Environments.Production];

    [Theory]
    [MemberData(nameof(AllEnvironments))]
    public async Task Unhandled_exception_returns_a_generic_problem_without_message_or_stack_trace(string environment)
    {
        await using var factory = await ThrowingFactoryAsync(environment, new Capture());
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain(nameof(InvalidOperationException), text);
        Assert.DoesNotContain(" at ", text);
        Assert.DoesNotContain("Sender", text);
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal(500, body.GetProperty("status").GetInt32());
        Assert.Equal("An unexpected error occurred.", body.GetProperty("title").GetString());
        Assert.Equal("The server could not complete the request.", body.GetProperty("detail").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-15.6.1", body.GetProperty("type").GetString());
        Assert.Equal("/v1/booking/ping", body.GetProperty("instance").GetString());
        Assert.Equal("unexpected", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Trace_id_in_the_body_matches_the_request_activity()
    {
        var capture = new Capture();
        await using var factory = await ThrowingFactoryAsync(Environments.Production, capture);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/v1/booking/ping");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var activity = Assert.Single(RequestActivities(capture));
        Assert.Equal(activity.TraceId.ToString(), body.GetProperty("traceId").GetString());
    }

    [Theory]
    [MemberData(nameof(AllEnvironments))]
    public async Task Exception_is_logged_once_as_a_structured_error_with_the_exception(string environment)
    {
        var capture = new Capture();
        await using var factory = await ThrowingFactoryAsync(environment, capture);
        using var client = factory.CreateClient();

        await client.GetAsync("/v1/booking/ping");

        var entry = Assert.Single(capture.Logs, e => e.Error is not null);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(capture.Thrown, entry.Error);
        Assert.Contains(entry.State, f => f.Item1 == "Path" && f.Item2?.ToString() == "/v1/booking/ping");
        Assert.Contains(entry.State, f => f.Item1 == "Method" && f.Item2?.ToString() == "GET");
    }

    [Theory]
    [MemberData(nameof(AllEnvironments))]
    public async Task Exception_is_recorded_once_on_the_request_activity(string environment)
    {
        var capture = new Capture();
        await using var factory = await ThrowingFactoryAsync(environment, capture);
        using var client = factory.CreateClient();

        await client.GetAsync("/v1/booking/ping");

        var activity = Assert.Single(RequestActivities(capture));
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        var recorded = Assert.Single(activity.Events, e => e.Name == "exception");
        Assert.Equal(typeof(InvalidOperationException).FullName, recorded.Tags.Single(t => t.Key == "exception.type").Value);
    }

    [Theory]
    [MemberData(nameof(AllEnvironments))]
    public async Task Exception_increments_the_failed_results_counter_with_status_500_and_unexpected(string environment)
    {
        var capture = new Capture();
        await using var factory = await ThrowingFactoryAsync(environment, capture);
        using var client = factory.CreateClient();
        var measurements = new List<(long Value, int Status, string Code)>();
        using var listener = ListenToFailedResults(factory, measurements);

        await client.GetAsync("/v1/booking/ping");

        lock (measurements)
        {
            Assert.Equal([(1L, 500, "unexpected")], measurements);
        }
    }

    [Theory]
    [InlineData("Development", 400, "The request is invalid.", "15.5.1")]
    [InlineData("Production", 400, "The request is invalid.", "15.5.1")]
    [InlineData("Development", 413, "The request body is too large.", "15.5.14")]
    [InlineData("Production", 413, "The request body is too large.", "15.5.14")]
    public async Task Bad_http_requests_return_their_own_status_with_generic_text_and_are_not_unexpected(string environment, int status, string title, string section)
    {
        var capture = new Capture
        {
            Fail = _ => Task.FromResult<Exception>(new BadHttpRequestException(Secret, status)),
        };
        await using var factory = await ThrowingFactoryAsync(environment, capture);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        var measurements = new List<(long Value, int Status, string Code)>();
        using var listener = ListenToFailedResults(factory, measurements);

        var response = await client.GetAsync("/v1/booking/ping");

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain(nameof(BadHttpRequestException), text);
        Assert.DoesNotContain(" at ", text);
        var body = JsonSerializer.Deserialize<JsonElement>(text);
        Assert.Equal(status, body.GetProperty("status").GetInt32());
        Assert.Equal(title, body.GetProperty("title").GetString());
        Assert.Equal("The server could not process the request.", body.GetProperty("detail").GetString());
        Assert.Equal("https://tools.ietf.org/html/rfc9110#section-" + section, body.GetProperty("type").GetString());
        Assert.Equal("/v1/booking/ping", body.GetProperty("instance").GetString());
        Assert.Equal("bad_request", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
        Assert.DoesNotContain(capture.Logs, e => e.Level >= LogLevel.Error && e.Error is not null);
        lock (measurements)
        {
            Assert.Equal([(1L, status, "bad_request")], measurements);
        }
    }

    [Fact]
    public async Task Client_aborts_are_neither_logged_as_errors_nor_counted()
    {
        var capture = new Capture
        {
            Fail = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return new InvalidOperationException("unreachable");
            },
        };
        await using var factory = await ThrowingFactoryAsync(Environments.Production, capture);
        using var client = factory.CreateClient();
        var measurements = new List<(long Value, int Status, string Code)>();
        using var listener = ListenToFailedResults(factory, measurements);
        using var abort = new CancellationTokenSource();

        var request = client.GetAsync("/v1/booking/ping", abort.Token);
        await capture.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await abort.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await Task.Delay(500);

        lock (capture.Logs)
        {
            Assert.DoesNotContain(capture.Logs, e => e.Level >= LogLevel.Error && e.Error is not null);
        }

        lock (measurements)
        {
            Assert.Empty(measurements);
        }
    }

    private static List<Activity> RequestActivities(Capture capture)
    {
        lock (capture.Activities)
        {
            return capture.Activities.Where(a => a.Source.Name == "Microsoft.AspNetCore").ToList();
        }
    }

    private async Task<WebApplicationFactory<Program>> ThrowingFactoryAsync(string environment, Capture capture)
    {
        var connectionString = environment == Environments.Development ? await postgres.CreateDatabaseAsync() : null;
        return ApiFactory.Create(environment, connectionString).WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddScoped<ISender>(_ => new ThrowingSender(capture));
            services.AddSingleton<ILoggerProvider>(new CapturingLoggerProvider(capture));
            services.ConfigureOpenTelemetryTracerProvider((_, tracing) => tracing.AddProcessor(new ActivityRecorder(capture)));
        }));
    }

    private static MeterListener ListenToFailedResults(WebApplicationFactory<Program> factory, List<(long, int, string)> measurements)
    {
        var meterFactory = factory.Services.GetRequiredService<IMeterFactory>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == "slotify.api.failed_results" && ReferenceEquals(instrument.Meter.Scope, meterFactory))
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
        return listener;
    }

    private sealed class Capture
    {
        public Exception? Thrown { get; set; }

        public Func<CancellationToken, Task<Exception>> Fail { get; set; } = _ => Task.FromResult<Exception>(new InvalidOperationException(Secret));

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<(LogLevel Level, Exception? Error, List<(string, object?)> State)> Logs { get; } = [];

        public List<Activity> Activities { get; } = [];
    }

    private sealed class ActivityRecorder(Capture capture) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            lock (capture.Activities)
            {
                capture.Activities.Add(data);
            }
        }
    }

    private sealed class CapturingLoggerProvider(Capture capture) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(capture);

        public void Dispose()
        {
        }

        private sealed class Logger(Capture capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var fields = (state as IEnumerable<KeyValuePair<string, object?>>)?.Select(p => (p.Key, p.Value)).ToList() ?? [];
                lock (capture.Logs)
                {
                    capture.Logs.Add((logLevel, exception, fields));
                }
            }
        }
    }

    private sealed class ThrowingSender(Capture capture) : ISender
    {
        public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            capture.Started.TrySetResult();
            capture.Thrown = await capture.Fail(cancellationToken);
            throw capture.Thrown;
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
            where TRequest : IRequest => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}

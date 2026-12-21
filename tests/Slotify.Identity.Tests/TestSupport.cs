using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Slotify.Identity.Tests;

internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public List<string> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    public string All()
    {
        lock (Entries)
        {
            return string.Join('\n', Entries);
        }
    }

    private sealed class Logger(CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var fields = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(';', pairs.Select(pair => $"{pair.Key}={pair.Value}"))
                : string.Empty;
            lock (owner.Entries)
            {
                owner.Entries.Add($"{logLevel} {formatter(state, exception)} {fields} {exception}");
            }
        }
    }
}

internal sealed class OutcomeListener : IDisposable
{
    private readonly MeterListener listener = new();

    public OutcomeListener(IMeterFactory meterFactory, string counterName = "slotify.identity.registrations", string meterName = "Slotify.Identity")
    {
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == meterName && ReferenceEquals(instrument.Meter.Scope, meterFactory) && instrument.Name == counterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "outcome")
                {
                    lock (Outcomes)
                    {
                        Outcomes.Add(((string)tag.Value!, value));
                    }
                }
            }
        });
        listener.Start();
    }

    public List<(string Outcome, long Value)> Outcomes { get; } = [];

    public void Dispose() => listener.Dispose();
}

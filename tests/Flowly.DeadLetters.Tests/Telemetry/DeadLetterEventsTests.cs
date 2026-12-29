using System.Diagnostics.Metrics;
using Flowly.DeadLetters.Telemetry;
using Flowly.MessageInfrastructure.Telemetry;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Tests.Telemetry;

public class DeadLetterEventsTests
{
    [Collection(TelemetryTestCollection.Name)]
    public class DeadLetterRecorded
    {
        [Fact]
        public void ForQueue_LogsStructuredWarningAndRecordsCounterWhenTelemetryIsEnabled()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var deadLetterEvents = new DeadLetterEvents(logger, new FlowlyOptions { EnableTelemetry = true });

            deadLetterEvents.DeadLetterRecorded("msg-1", "primary", "orders", null);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal(new EventId(1, "DeadLetterRecorded"), entry.EventId);
            Assert.Equal(FlowlyInstrumentationConstants.DeadLettersRecorded, entry.Properties["FlowlyEvent"]);
            Assert.Equal("msg-1", entry.Properties["FlowlyMessageId"]);
            Assert.Equal("orders", entry.Properties["FlowlyDestination"]);
            Assert.Equal("primary", entry.Properties["FlowlyProvider"]);

            var measurement = Assert.Single(measurements);
            Assert.Equal(FlowlyInstrumentationConstants.DeadLettersRecorded, measurement.Name);
            Assert.Equal(1, measurement.Value);
            Assert.Equal("orders", measurement.Tags[FlowlyInstrumentationConstants.MessagingDestinationName]);
        }

        [Fact]
        public void ForSubscription_FormatsDestinationAsTopicSlashSubscription()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var deadLetterEvents = new DeadLetterEvents(logger, new FlowlyOptions { EnableTelemetry = true });

            deadLetterEvents.DeadLetterRecorded("msg-2", "secondary", "order-placed", "billing");

            var entry = Assert.Single(logger.Entries);
            Assert.Equal("order-placed/billing", entry.Properties["FlowlyDestination"]);
            Assert.Equal("secondary", entry.Properties["FlowlyProvider"]);

            var measurement = Assert.Single(measurements);
            Assert.Equal("order-placed/billing", measurement.Tags[FlowlyInstrumentationConstants.MessagingDestinationName]);
        }

        [Fact]
        public void WithTelemetryDisabled_StillLogsWarningWithoutRecordingCounter()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var deadLetterEvents = new DeadLetterEvents(logger, new FlowlyOptions { EnableTelemetry = false });

            deadLetterEvents.DeadLetterRecorded("msg-3", "primary", "orders", null);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal(FlowlyInstrumentationConstants.DeadLettersRecorded, entry.Properties["FlowlyEvent"]);
            Assert.Equal("msg-3", entry.Properties["FlowlyMessageId"]);
            Assert.Empty(measurements);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class DeadLetterRequeueSucceeded
    {
        [Fact]
        public void ForQueue_LogsStructuredInformationAndRecordsCounterWhenTelemetryIsEnabled()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements, FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded);
            var logger = new CapturingLogger();
            using var deadLetterEvents = new DeadLetterEvents(logger, new FlowlyOptions { EnableTelemetry = true });

            deadLetterEvents.DeadLetterRequeueSucceeded("msg-1", "primary", "orders", null, "ops@example.com");

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal(new EventId(2, "DeadLetterRequeueSucceeded"), entry.EventId);
            Assert.Equal(FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded, entry.Properties["FlowlyEvent"]);
            Assert.Equal("msg-1", entry.Properties["FlowlyMessageId"]);
            Assert.Equal("orders", entry.Properties["FlowlyDestination"]);
            Assert.Equal("primary", entry.Properties["FlowlyProvider"]);
            Assert.Equal("ops@example.com", entry.Properties["FlowlyRequeuedBy"]);

            var measurement = Assert.Single(measurements);
            Assert.Equal(FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded, measurement.Name);
            Assert.Equal(1, measurement.Value);
            Assert.Equal("orders", measurement.Tags[FlowlyInstrumentationConstants.MessagingDestinationName]);
        }

        [Fact]
        public void ForSubscriptionWithNullProviderAndRequeuedBy_FormatsDestinationAndDefaultsUnknownFields()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements, FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded);
            var logger = new CapturingLogger();
            using var deadLetterEvents = new DeadLetterEvents(logger, new FlowlyOptions { EnableTelemetry = true });

            deadLetterEvents.DeadLetterRequeueSucceeded("msg-2", null, "order-placed", "billing", null);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal("order-placed/billing", entry.Properties["FlowlyDestination"]);
            Assert.Equal("unknown", entry.Properties["FlowlyProvider"]);
            Assert.Equal("unknown", entry.Properties["FlowlyRequeuedBy"]);
        }

        [Fact]
        public void WithTelemetryDisabled_StillLogsInformationWithoutRecordingCounter()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements, FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded);
            var logger = new CapturingLogger();
            using var deadLetterEvents = new DeadLetterEvents(logger, new FlowlyOptions { EnableTelemetry = false });

            deadLetterEvents.DeadLetterRequeueSucceeded("msg-3", "primary", "orders", null, "ops@example.com");

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal(FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded, entry.Properties["FlowlyEvent"]);
            Assert.Empty(measurements);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class Dispose
    {
        [Fact]
        public void WithTelemetryEnabled_CanBeCalledMultipleTimes()
        {
            var deadLetterEvents = new DeadLetterEvents(new CapturingLogger(), new FlowlyOptions { EnableTelemetry = true });

            deadLetterEvents.Dispose();
            deadLetterEvents.Dispose();
        }

        [Fact]
        public void WithTelemetryDisabled_DoesNotThrow()
        {
            var deadLetterEvents = new DeadLetterEvents(new CapturingLogger(), new FlowlyOptions { EnableTelemetry = false });

            deadLetterEvents.Dispose();
        }
    }

    private static MeterListener CreateCounterListener(
        List<(string Name, long Value, Dictionary<string, object?> Tags)> measurements,
        string instrumentName = FlowlyInstrumentationConstants.DeadLettersRecorded)
    {
        var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == FlowlyInstrumentationConstants.MeterName &&
                instrument.Name == instrumentName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var tagDictionary = new Dictionary<string, object?>();

            foreach (var tag in tags)
            {
                tagDictionary[tag.Key] = tag.Value;
            }

            measurements.Add((instrument.Name, value, tagDictionary));
        });
        meterListener.Start();

        return meterListener;
    }

    private sealed class CapturingLogger : ILogger<DeadLetterEvents>
    {
        public List<(LogLevel Level, EventId EventId, string Message, Dictionary<string, object?> Properties)> Entries { get; } = [];

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = new Dictionary<string, object?>();

            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                foreach (var pair in values)
                {
                    properties[pair.Key] = pair.Value;
                }
            }

            Entries.Add((logLevel, eventId, formatter(state, exception), properties));
        }
    }
}

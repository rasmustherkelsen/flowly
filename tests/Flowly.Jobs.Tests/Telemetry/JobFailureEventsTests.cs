using System.Diagnostics.Metrics;
using Flowly.Jobs.Telemetry;
using Flowly.MessageInfrastructure.Telemetry;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.Tests.Telemetry;

public class JobFailureEventsTests
{
    [Collection(TelemetryTestCollection.Name)]
    public class FailureRecorded
    {
        [Fact]
        public void LogsStructuredWarningAndRecordsCounterWhenTelemetryIsEnabled()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var jobFailureEvents = new JobFailureEvents(logger, new FlowlyOptions { EnableTelemetry = true });
            var jobId = Guid.NewGuid();

            jobFailureEvents.FailureRecorded(jobId, "ImportOrders", JobFailureKinds.Handler, recurring: false, endedAttempt: 2);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal(new EventId(1, "JobFailureRecorded"), entry.EventId);
            Assert.Equal(FlowlyInstrumentationConstants.JobFailuresRecorded, entry.Properties["FlowlyEvent"]);
            Assert.Equal(jobId, entry.Properties["FlowlyJobId"]);
            Assert.Equal("ImportOrders", entry.Properties["FlowlyJobType"]);
            Assert.Equal(JobFailureKinds.Handler, entry.Properties["FlowlyFailureKind"]);
            Assert.Equal(false, entry.Properties["FlowlyRecurring"]);
            Assert.Equal(2, entry.Properties["FlowlyEndedAttempt"]);

            var measurement = Assert.Single(measurements);
            Assert.Equal(FlowlyInstrumentationConstants.JobFailuresRecorded, measurement.Name);
            Assert.Equal(1, measurement.Value);
            Assert.Equal("ImportOrders", measurement.Tags[FlowlyInstrumentationConstants.JobType]);
            Assert.Equal(JobFailureKinds.Handler, measurement.Tags[FlowlyInstrumentationConstants.FailureKind]);
        }

        [Fact]
        public void WithTelemetryDisabled_StillLogsStructuredWarningWithoutRecordingCounter()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var jobFailureEvents = new JobFailureEvents(logger, new FlowlyOptions { EnableTelemetry = false });
            var jobId = Guid.NewGuid();

            jobFailureEvents.FailureRecorded(jobId, "NightlyReport", JobFailureKinds.Missed, recurring: true, endedAttempt: null);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, entry.Level);
            Assert.Equal(FlowlyInstrumentationConstants.JobFailuresRecorded, entry.Properties["FlowlyEvent"]);
            Assert.Equal(jobId, entry.Properties["FlowlyJobId"]);
            Assert.Equal("NightlyReport", entry.Properties["FlowlyJobType"]);
            Assert.Equal(JobFailureKinds.Missed, entry.Properties["FlowlyFailureKind"]);
            Assert.Equal(true, entry.Properties["FlowlyRecurring"]);
            Assert.Null(entry.Properties["FlowlyEndedAttempt"]);
            Assert.Empty(measurements);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class HungJobRecovered
    {
        [Fact]
        public void LogsStructuredInformationAndRecordsCounterWhenTelemetryIsEnabled()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var jobFailureEvents = new JobFailureEvents(logger, new FlowlyOptions { EnableTelemetry = true });
            var jobId = Guid.NewGuid();

            jobFailureEvents.HungJobRecovered(jobId, "ImportOrders", recurring: true);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal(new EventId(2, "JobHungRecovered"), entry.EventId);
            Assert.Equal(FlowlyInstrumentationConstants.JobHungRecovered, entry.Properties["FlowlyEvent"]);
            Assert.Equal(jobId, entry.Properties["FlowlyJobId"]);
            Assert.Equal("ImportOrders", entry.Properties["FlowlyJobType"]);
            Assert.Equal(true, entry.Properties["FlowlyRecurring"]);

            var measurement = Assert.Single(measurements);
            Assert.Equal(FlowlyInstrumentationConstants.JobHungRecovered, measurement.Name);
            Assert.Equal(1, measurement.Value);
            Assert.Equal("ImportOrders", measurement.Tags[FlowlyInstrumentationConstants.JobType]);
        }

        [Fact]
        public void WithTelemetryDisabled_StillLogsInformationWithoutRecordingCounter()
        {
            var measurements = new List<(string Name, long Value, Dictionary<string, object?> Tags)>();
            using var meterListener = CreateCounterListener(measurements);
            var logger = new CapturingLogger();
            using var jobFailureEvents = new JobFailureEvents(logger, new FlowlyOptions { EnableTelemetry = false });
            var jobId = Guid.NewGuid();

            jobFailureEvents.HungJobRecovered(jobId, "ImportOrders", recurring: false);

            var entry = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal(FlowlyInstrumentationConstants.JobHungRecovered, entry.Properties["FlowlyEvent"]);
            Assert.Equal(false, entry.Properties["FlowlyRecurring"]);
            Assert.Empty(measurements);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class Dispose
    {
        [Fact]
        public void WithTelemetryEnabled_CanBeCalledMultipleTimes()
        {
            var jobFailureEvents = new JobFailureEvents(new CapturingLogger(), new FlowlyOptions { EnableTelemetry = true });

            jobFailureEvents.Dispose();
            jobFailureEvents.Dispose();
        }

        [Fact]
        public void WithTelemetryDisabled_DoesNotThrow()
        {
            var jobFailureEvents = new JobFailureEvents(new CapturingLogger(), new FlowlyOptions { EnableTelemetry = false });

            jobFailureEvents.Dispose();
        }
    }

    private static MeterListener CreateCounterListener(List<(string Name, long Value, Dictionary<string, object?> Tags)> measurements)
    {
        var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == FlowlyInstrumentationConstants.MeterName &&
                instrument.Name is FlowlyInstrumentationConstants.JobFailuresRecorded or FlowlyInstrumentationConstants.JobHungRecovered)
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

    private sealed class CapturingLogger : ILogger<JobFailureEvents>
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

using System.Diagnostics.Metrics;
using Flowly.MessageInfrastructure.Telemetry;
using Microsoft.Extensions.Logging;

namespace Flowly.Jobs.Telemetry;

internal sealed partial class JobFailureEvents : IJobFailureEvents, IDisposable
{
    private readonly ILogger<JobFailureEvents> _logger;
    private readonly Meter? _meter;
    private readonly Counter<long>? _failuresRecorded;
    private readonly Counter<long>? _hungRecovered;

    public JobFailureEvents(ILogger<JobFailureEvents> logger, FlowlyOptions options)
    {
        _logger = logger;

        if (!options.EnableTelemetry) return;

        _meter = new Meter(FlowlyInstrumentationConstants.MeterName);
        _failuresRecorded = _meter.CreateCounter<long>(FlowlyInstrumentationConstants.JobFailuresRecorded);
        _hungRecovered = _meter.CreateCounter<long>(FlowlyInstrumentationConstants.JobHungRecovered);
    }

    public void FailureRecorded(Guid jobIdentifier, string jobTypeName, string failureKind, bool recurring, int? endedAttempt)
    {
        LogFailureRecorded(FlowlyInstrumentationConstants.JobFailuresRecorded, jobIdentifier, jobTypeName, failureKind, recurring, endedAttempt);

        _failuresRecorded?.Add(
            1,
            new KeyValuePair<string, object?>(FlowlyInstrumentationConstants.JobType, jobTypeName),
            new KeyValuePair<string, object?>(FlowlyInstrumentationConstants.FailureKind, failureKind));
    }

    public void HungJobRecovered(Guid jobIdentifier, string jobTypeName, bool recurring)
    {
        LogHungJobRecovered(FlowlyInstrumentationConstants.JobHungRecovered, jobIdentifier, jobTypeName, recurring);

        _hungRecovered?.Add(1, new KeyValuePair<string, object?>(FlowlyInstrumentationConstants.JobType, jobTypeName));
    }

    public void Dispose() => _meter?.Dispose();

    [LoggerMessage(
        EventId = 1,
        EventName = "JobFailureRecorded",
        Level = LogLevel.Warning,
        Message = "{FlowlyEvent}: job {FlowlyJobId} of type {FlowlyJobType} failed ({FlowlyFailureKind}, recurring: {FlowlyRecurring}, ended attempt: {FlowlyEndedAttempt})")]
    private partial void LogFailureRecorded(
        string flowlyEvent,
        Guid flowlyJobId,
        string flowlyJobType,
        string flowlyFailureKind,
        bool flowlyRecurring,
        int? flowlyEndedAttempt);

    [LoggerMessage(
        EventId = 2,
        EventName = "JobHungRecovered",
        Level = LogLevel.Information,
        Message = "{FlowlyEvent}: job {FlowlyJobId} of type {FlowlyJobType} was marked failed as hung but is alive (recurring: {FlowlyRecurring})")]
    private partial void LogHungJobRecovered(string flowlyEvent, Guid flowlyJobId, string flowlyJobType, bool flowlyRecurring);
}

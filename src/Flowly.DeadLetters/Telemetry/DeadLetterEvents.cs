using System.Diagnostics.Metrics;
using Flowly.MessageInfrastructure.Telemetry;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Telemetry;

internal sealed partial class DeadLetterEvents : IDeadLetterEvents, IDisposable
{
    private readonly ILogger<DeadLetterEvents> _logger;
    private readonly Meter? _meter;
    private readonly Counter<long>? _deadLettersRecorded;
    private readonly Counter<long>? _deadLettersRequeueSucceeded;

    public DeadLetterEvents(ILogger<DeadLetterEvents> logger, FlowlyOptions options)
    {
        _logger = logger;

        if (!options.EnableTelemetry)
            return;

        _meter = new Meter(FlowlyInstrumentationConstants.MeterName);
        _deadLettersRecorded = _meter.CreateCounter<long>(FlowlyInstrumentationConstants.DeadLettersRecorded);
        _deadLettersRequeueSucceeded = _meter.CreateCounter<long>(FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded);
    }

    public void DeadLetterRecorded(string messageId, string providerName, string queueName, string? subscriptionName)
    {
        var destination = subscriptionName is null ? queueName : $"{queueName}/{subscriptionName}";

        LogDeadLetterRecorded(FlowlyInstrumentationConstants.DeadLettersRecorded, messageId, destination, providerName);

        _deadLettersRecorded?.Add(1, new KeyValuePair<string, object?>(FlowlyInstrumentationConstants.MessagingDestinationName, destination));
    }

    public void DeadLetterRequeueSucceeded(string messageId, string? providerName, string queueName, string? subscriptionName, string? requeuedBy)
    {
        var destination = subscriptionName is null ? queueName : $"{queueName}/{subscriptionName}";

        LogDeadLetterRequeueSucceeded(
            FlowlyInstrumentationConstants.DeadLettersRequeueSucceeded,
            messageId,
            destination,
            providerName ?? "unknown",
            requeuedBy ?? "unknown");

        _deadLettersRequeueSucceeded?.Add(1, new KeyValuePair<string, object?>(FlowlyInstrumentationConstants.MessagingDestinationName, destination));
    }

    public void Dispose() => _meter?.Dispose();

    [LoggerMessage(
        EventId = 1,
        EventName = "DeadLetterRecorded",
        Level = LogLevel.Warning,
        Message = "{FlowlyEvent}: message {FlowlyMessageId} was dead-lettered on {FlowlyDestination} of provider {FlowlyProvider}")]
    private partial void LogDeadLetterRecorded(
        string flowlyEvent,
        string flowlyMessageId,
        string flowlyDestination,
        string flowlyProvider);

    [LoggerMessage(
        EventId = 2,
        EventName = "DeadLetterRequeueSucceeded",
        Level = LogLevel.Information,
        Message = "{FlowlyEvent}: requeued dead letter {FlowlyMessageId} on {FlowlyDestination} of provider {FlowlyProvider} (requeued by {FlowlyRequeuedBy}) succeeded and was removed")]
    private partial void LogDeadLetterRequeueSucceeded(
        string flowlyEvent,
        string flowlyMessageId,
        string flowlyDestination,
        string flowlyProvider,
        string flowlyRequeuedBy);
}

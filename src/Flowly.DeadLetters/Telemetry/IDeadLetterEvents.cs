namespace Flowly.DeadLetters.Telemetry;

/// <summary>
///     Reports each dead letter that dead letter tracking stores for the first time, as a warning log entry and, when telemetry
///     is enabled, a counter, so that alerting can react to new dead letters without polling the database.
/// </summary>
internal interface IDeadLetterEvents
{
    /// <summary>
    ///     Reports a dead letter that was stored for the first time. Dead letters that were already stored are not reported again.
    ///     The dead-letter reason is left out because it can hold exception text; it stays in the stored record.
    /// </summary>
    /// <param name="messageId">The id of the dead-lettered message.</param>
    /// <param name="providerName">The name of the provider the dead letter was read from.</param>
    /// <param name="queueName">The queue, or topic for a subscription, the message was dead-lettered on.</param>
    /// <param name="subscriptionName">The subscription the message was dead-lettered on, or <see langword="null" /> for a queue.</param>
    void DeadLetterRecorded(string messageId, string providerName, string queueName, string? subscriptionName);
}

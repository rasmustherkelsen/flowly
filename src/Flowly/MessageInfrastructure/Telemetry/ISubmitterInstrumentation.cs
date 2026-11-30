using System.Diagnostics;
using Flowly.Transport;

namespace Flowly.MessageInfrastructure.Telemetry;

/// <summary>
///     Provides OpenTelemetry tracing and metrics instrumentation for message and job submitters. The framework resolves this
///     interface from the DI container and calls its methods at defined points in the message send lifecycle.
///     Two implementations are registered depending on <see cref="FlowlyOptions.EnableTelemetry" />:
///     <c>SubmitterInstrumentation</c> (active) and <c>NullSubmitterInstrumentation</c> (no-op).
/// </summary>
/// <remarks>
///     A custom implementation registered in place of the built-in one, or a decorator around it, owns the activity that
///     <see cref="StartSending" /> returns: Flowly's senders set the <c>outcome</c> tag (<c>success</c> or <c>failed</c>) and, on
///     failure, <see cref="ActivityStatusCode.Error" /> on exactly that activity, whatever it is, and dispose it when the send
///     completes. <see cref="RecordSent" /> and <see cref="RecordFailed" /> are expected to record metrics only. Return
///     <see langword="null" /> when no span is started; never return <see cref="Activity.Current" /> or another activity that the
///     implementation did not start, because it would get the outcome and be stopped.
/// </remarks>
public interface ISubmitterInstrumentation
{
    /// <summary>
    ///     <see langword="true" /> when telemetry is active; <see langword="false" /> for the no-op implementation.
    /// </summary>
    bool IsEnabled { get; }

    /// <summary>
    ///     Starts an <see cref="Activity" /> for a send operation and injects W3C trace context into the outgoing
    ///     message properties. Called by the message sender before invoking
    ///     <see cref="IMessageBusSender.SendMessage{TMessage}" />.
    /// </summary>
    /// <param name="queueName">The target queue or topic name.</param>
    /// <param name="messagingSystem">The transport identifier (e.g. <c>"azure-service-bus"</c>).</param>
    /// <param name="messageId">The unique message identifier to attach to the span.</param>
    /// <returns>
    ///     The started <see cref="Activity" />, on which the sender sets the outcome and the error status and which it disposes when
    ///     the send completes; or <see langword="null" /> if telemetry is disabled or no span is started.
    /// </returns>
    /// <remarks>
    ///     When <see cref="Activity.Current" /> is an unrecorded activity of the caller, the span is the root span of a fresh trace and
    ///     <see cref="Activity.Current" /> is cleared while it starts, so once the span stops <see cref="Activity.Current" /> is
    ///     <see langword="null" /> for the rest of a synchronous caller; call it from an asynchronous method, or restore
    ///     <see cref="Activity.Current" /> afterwards, to keep the caller's activity.
    /// </remarks>
    Activity? StartSending(string queueName, string messagingSystem, string messageId);

    /// <summary>
    ///     Increments the <c>flowly.message.submitter.sent</c> counter and records send duration. Called after the
    ///     message is successfully handed off to the broker.
    /// </summary>
    /// <param name="queueName">The target queue or topic name.</param>
    /// <param name="durationMs">The elapsed send time in milliseconds.</param>
    void RecordSent(string queueName, double durationMs);

    /// <summary>
    ///     Increments the <c>flowly.message.submitter.failed</c> counter. Called when the send operation throws.
    /// </summary>
    /// <param name="queueName">The target queue or topic name.</param>
    void RecordFailed(string queueName);
}
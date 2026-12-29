using System.Diagnostics;

namespace Flowly.MessageInfrastructure.Telemetry;

/// <summary>
///     String constants for OpenTelemetry meter names, activity source names, W3C messaging semantic convention
///     attribute names, and Flowly metric instrument names. Use these constants when configuring
///     <c>MeterProviderBuilder</c> or <c>TracerProviderBuilder</c> in <c>Flowly.OpenTelemetry</c>, or when querying
///     metrics by name.
/// </summary>
public static class FlowlyInstrumentationConstants
{
    /// <summary>The OTel meter name used for all Flowly metrics (<c>"Flowly"</c>).</summary>
    public const string MeterName = "Flowly";

    /// <summary>The OTel activity source name used for all Flowly traces (<c>"Flowly"</c>).</summary>
    public const string ActivitySourceName = "Flowly";

    /// <summary>OTel semantic convention: the messaging system (e.g. <c>azure-service-bus</c>).</summary>
    public const string MessagingSystem = "messaging.system";

    /// <summary>OTel semantic convention: the destination queue or topic name.</summary>
    public const string MessagingDestinationName = "messaging.destination.name";

    /// <summary>OTel semantic convention: the operation type (e.g. <c>publish</c>, <c>receive</c>).</summary>
    public const string MessagingOperationType = "messaging.operation.type";

    /// <summary>OTel semantic convention: the broker-assigned message identifier.</summary>
    public const string MessagingMessageId = "messaging.message.id";

    /// <summary>OTel semantic convention: the correlation / conversation identifier.</summary>
    public const string MessagingMessageConversationId = "messaging.message.conversation_id";

    /// <summary>Counter: number of messages received by handlers.</summary>
    public const string HandlerMessagesReceived = "flowly.message.handler.received";

    /// <summary>Counter: number of messages successfully processed by handlers.</summary>
    public const string HandlerMessagesSucceeded = "flowly.message.handler.succeeded";

    /// <summary>Counter: number of messages that permanently failed (dead-lettered or discarded) in handlers.</summary>
    public const string HandlerMessagesFailed = "flowly.message.handler.failed";

    /// <summary>Counter: number of messages re-published for a retry attempt by handlers.</summary>
    public const string HandlerMessagesRetried = "flowly.message.handler.retried";

    /// <summary>Counter: number of times a stream handler halted consumption after exhausting its in-process retries.</summary>
    public const string HandlerMessagesHalted = "flowly.message.handler.halted";

    /// <summary>
    ///     Gauge: the current state of each stream partition owned by this process, as <c>0</c> (running), <c>1</c> (waiting for an
    ///     unresolved start position) or <c>2</c> (halted after exhausted retries); a partition that is revoked stops being reported.
    /// </summary>
    public const string StreamPartitionCurrentState = "flowly.message.stream.partition.state";

    /// <summary>Counter: number of times a stream partition entered a state, tagged <c>state=running|waiting|halted</c>.</summary>
    public const string StreamPartitionTransitions = "flowly.message.stream.partition.transitions";

    /// <summary>
    ///     Counter: number of stream messages a transport dropped because this process had no processing loop for the partition they
    ///     arrived on (a partition waiting for an unresolved start position, or a handover in progress), tagged with the queue
    ///     (<c>messaging.destination.name</c>), the <c>consumer</c> and the <c>partition</c>. Nothing is lost: a dropped message is replayed
    ///     from the stored position when the partition is processed again.
    /// </summary>
    public const string StreamPartitionDropped = "flowly.message.stream.partition.dropped";

    /// <summary>
    ///     Counter: number of times a RabbitMQ partitioned stream consumer stood down, that is kept its consumer closed for a cool-down after
    ///     several consecutive automatic recreations that still left a partition waiting for an unresolved start position, so the broker can
    ///     hand the partitions to another instance. Tagged with the queue (<c>messaging.destination.name</c>) and the <c>consumer</c>.
    ///     Nothing is lost: the partitions are replayed from the stored position when they are processed again.
    /// </summary>
    public const string StreamPartitionStandDowns = "flowly.message.stream.partition.stand_downs";

    /// <summary>Histogram: message processing duration in milliseconds for handlers.</summary>
    public const string HandlerProcessingDuration = "flowly.message.handler.duration";

    /// <summary>Counter: number of times a message stream's checkpoint position was successfully saved.</summary>
    public const string CheckpointSaved = "flowly.message.checkpoint.saved";

    /// <summary>Histogram: checkpoint save duration in milliseconds.</summary>
    public const string CheckpointSaveDuration = "flowly.message.checkpoint.save.duration";

    /// <summary>Counter: number of checkpoint save failures.</summary>
    public const string CheckpointSaveFailed = "flowly.message.checkpoint.save.failed";

    /// <summary>Counter: number of times a message stream's start position was resolved, tagged <c>outcome=resumed|fresh</c>.</summary>
    public const string CheckpointResolved = "flowly.message.checkpoint.resolved";

    /// <summary>Counter: number of messages successfully sent by submitters.</summary>
    public const string SubmitterMessagesSent = "flowly.message.submitter.sent";

    /// <summary>Counter: number of send failures by submitters.</summary>
    public const string SubmitterMessagesFailed = "flowly.message.submitter.failed";

    /// <summary>Histogram: message send duration in milliseconds for submitters.</summary>
    public const string SubmitterSendDuration = "flowly.message.submitter.duration";

    /// <summary>Gauge: current number of pending dead-lettered messages across all tracked queues.</summary>
    public const string DeadLettersPending = "flowly.deadletter.pending";

    /// <summary>Counter: number of dead-lettered messages that were successfully requeued.</summary>
    public const string DeadLettersRequeued = "flowly.deadletter.requeued";

    /// <summary>Counter: number of dead-lettered messages that were discarded.</summary>
    public const string DeadLettersDiscarded = "flowly.deadletter.discarded";

    /// <summary>
    ///     Counter: number of dead letters newly persisted by dead letter tracking, tagged with the source queue or
    ///     <c>topic/subscription</c> (<see cref="MessagingDestinationName"/>). Each one is also logged as a <c>flowly.deadletter.recorded</c>
    ///     warning in the <c>Flowly.DeadLetters.Telemetry.DeadLetterEvents</c> log category, whether or not telemetry is enabled.
    /// </summary>
    public const string DeadLettersRecorded = "flowly.deadletter.recorded";

    /// <summary>
    ///     Counter: number of requeued dead letters that succeeded and were removed from the tracking store, tagged with the
    ///     source queue or <c>topic/subscription</c> (<see cref="MessagingDestinationName"/>). Each one is also logged as a
    ///     <c>flowly.deadletter.requeue_succeeded</c> information event in the <c>Flowly.DeadLetters.Telemetry.DeadLetterEvents</c>
    ///     log category, whether or not telemetry is enabled.
    /// </summary>
    public const string DeadLettersRequeueSucceeded = "flowly.deadletter.requeue_succeeded";

    /// <summary>Counter: number of Pending dead letters purged by the cleanup service for exceeding retention.</summary>
    public const string DeadLetterCleanupPendingPurged = "flowly.deadletter.cleanup.pending_purged";

    /// <summary>Counter: number of stale Requeued audit-trail rows purged by the cleanup service for exceeding retention.</summary>
    public const string DeadLetterCleanupRequeuedPurged = "flowly.deadletter.cleanup.requeued_purged";

    /// <summary>Gauge: current number of jobs in the <c>Failed</c> state.</summary>
    public const string JobsFailed = "flowly.job.failed";

    /// <summary>Gauge: current number of jobs in the <c>Started</c> state.</summary>
    public const string JobsRunning = "flowly.job.running";

    /// <summary>
    ///     Counter: number of times a job, or a run of a recurring job, entered the <c>Failed</c> state, tagged with the job type
    ///     (<see cref="JobType"/>) and the failure kind (<see cref="FailureKind"/>). A job that is reported failed again while it is already
    ///     failed is not counted twice. Each transition is also logged as a <c>flowly.job.failure_recorded</c> warning in the
    ///     <c>Flowly.Jobs.Telemetry.JobFailureEvents</c> log category, whether or not telemetry is enabled.
    /// </summary>
    public const string JobFailuresRecorded = "flowly.job.failure_recorded";

    /// <summary>
    ///     Counter: number of jobs that were marked failed as hung (or a recurring run marked failed for exceeding its maximum duration) and
    ///     then reported progress or completion, tagged with the job type (<see cref="JobType"/>). Each recovery is also logged as a
    ///     <c>flowly.job.hung_recovered</c> information event in the <c>Flowly.Jobs.Telemetry.JobFailureEvents</c> log category.
    /// </summary>
    public const string JobHungRecovered = "flowly.job.hung_recovered";

    /// <summary>Attribute: the job type name of a job metric.</summary>
    public const string JobType = "flowly.job.type";

    /// <summary>
    ///     Attribute: why a job failed: <c>handler</c>, <c>deserialization</c>, <c>start_deadline</c>, <c>send_failed</c>, <c>hung</c>,
    ///     <c>missed</c> or <c>unknown</c>.
    /// </summary>
    public const string FailureKind = "flowly.failure.kind";

    /// <summary>Counter: number of events received by event handlers.</summary>
    public const string EventHandlerMessagesReceived = "flowly.event.handler.received";

    /// <summary>Counter: number of events successfully processed by event handlers.</summary>
    public const string EventHandlerMessagesSucceeded = "flowly.event.handler.succeeded";

    /// <summary>Counter: number of events that permanently failed in event handlers.</summary>
    public const string EventHandlerMessagesFailed = "flowly.event.handler.failed";

    /// <summary>Counter: number of events re-published for a retry attempt by event handlers.</summary>
    public const string EventHandlerMessagesRetried = "flowly.event.handler.retried";

    /// <summary>Histogram: event processing duration in milliseconds for event handlers.</summary>
    public const string EventHandlerProcessingDuration = "flowly.event.handler.duration";

    /// <summary>Counter: number of events successfully raised by event publishers.</summary>
    public const string EventPublisherEventsRaised = "flowly.event.publisher.raised";

    /// <summary>Counter: number of event publish failures.</summary>
    public const string EventPublisherEventsFailed = "flowly.event.publisher.failed";

    /// <summary>Histogram: event publish duration in milliseconds.</summary>
    public const string EventPublisherRaiseDuration = "flowly.event.publisher.duration";

    /// <summary>Counter: number of call responses successfully sent by call handlers.</summary>
    public const string CallHandlerReplied = "flowly.call.handler.replied";

    /// <summary>Counter: number of call response sends that failed.</summary>
    public const string CallHandlerReplyFailed = "flowly.call.handler.reply.failed";

    /// <summary>Histogram: call response send duration in milliseconds.</summary>
    public const string CallHandlerReplyDuration = "flowly.call.handler.reply.duration";

    /// <summary>Counter: number of calls that completed successfully (response received before timeout).</summary>
    public const string CallerCallsSucceeded = "flowly.call.succeeded";

    /// <summary>Counter: number of calls that failed (timed out or threw).</summary>
    public const string CallerCallsFailed = "flowly.call.failed";

    /// <summary>Histogram: end-to-end call round-trip duration in milliseconds (from Call() to response).</summary>
    public const string CallerCallDuration = "flowly.call.duration";

    internal static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    /// <summary>
    ///     Resolves the <see cref="ActivityContext" /> to use as the parent for a producer (send/publish) span.
    /// </summary>
    /// <returns>
    ///     <c>default(ActivityContext)</c> when there is no <see cref="Activity.Current" />; the context of <see cref="Activity.Current" /> when it is
    ///     recorded, or when it or any of its local ancestors (<see cref="Activity.Parent" />) was started by Flowly's activity source (compared by
    ///     <see cref="ActivitySourceName" />); otherwise a fresh context with a new <see cref="ActivityTraceId" /> and the
    ///     <see cref="ActivityTraceFlags.Recorded" /> flag.
    /// </returns>
    /// <remarks>
    ///     <para>
    ///         Without a current activity the span is the root of a new trace, and a recorded current activity is its parent.
    ///     </para>
    ///     <para>
    ///         An unrecorded activity started by Flowly itself is a Flowly span the sampler decided not to record, which the OpenTelemetry SDK
    ///         still creates to carry that decision when it has no local parent (for example the <c>flowly.send</c> span of a queued job, or a
    ///         <c>flowly.handle</c> span of a received message). When the current activity is that span, or an unrecorded activity the handler
    ///         or application started inside it, its context is kept as the parent, so a send made there follows the "not sampled" decision and
    ///         is not recorded. The SDK usually creates no child activity of a local unrecorded parent at all; the send then has no span, and the
    ///         trace context that still propagates with the message is that of the current activity. The source is compared by name, so a second
    ///         load of the Flowly assembly behaves the same.
    ///     </para>
    ///     <para>
    ///         Any other unrecorded current activity belongs to the caller, for example the ASP.NET Core request activity when
    ///         <c>AddAspNetCoreInstrumentation()</c> is not registered. Passing <c>default(ActivityContext)</c> would not avoid it, because the .NET
    ///         runtime then falls back to <c>Activity.Current.Context</c> before invoking the listeners, and <c>ParentBasedSampler</c> would
    ///         propagate the "not sampled" decision and drop the Flowly span. A fresh context with a new <see cref="ActivityTraceId" /> and the
    ///         <see cref="ActivityTraceFlags.Recorded" /> flag starts the span in a new trace instead; <c>ParentBasedSampler</c> treats that flag as
    ///         a sampled parent and records the span.
    ///     </para>
    /// </remarks>
    internal static ActivityContext ResolveProducerParentContext()
    {
        var current = Activity.Current;

        if (current == null)
            return default;

        if (current.Recorded || HasFlowlyAncestorOrSelf(current))
            return current.Context;

        return new ActivityContext(ActivityTraceId.CreateRandom(), default, ActivityTraceFlags.Recorded);
    }

    /// <summary>
    ///     Starts a producer (send/publish) or dead letter operation span on <see cref="ActivitySource" />, parented as
    ///     <see cref="ResolveProducerParentContext" /> decides.
    /// </summary>
    /// <param name="name">The span name, for example <c>flowly.send {queueName}</c>.</param>
    /// <param name="kind">The <see cref="ActivityKind" /> of the span.</param>
    /// <param name="tags">The tags set on the span when it is created, visible to the sampler.</param>
    /// <param name="links">Optional <see cref="ActivityLink" />s of the span, or <see langword="null" /> for none.</param>
    /// <returns>The started <see cref="Activity" />, or <see langword="null" /> when no listener samples it.</returns>
    /// <remarks>
    ///     When the span starts a fresh trace because <see cref="Activity.Current" /> is an unrecorded activity of the caller,
    ///     <see cref="Activity.Current" /> is cleared while the span starts: otherwise the .NET runtime makes the caller's activity the
    ///     <see cref="Activity.Parent" /> of the span, and <see cref="Activity.ParentSpanId" /> would be the caller's span id, from another
    ///     trace, so a backend would show the span with a missing parent. The span is a root span of the fresh trace instead. When no span is
    ///     started, the caller's activity is restored as <see cref="Activity.Current" />; when one is, stopping it leaves
    ///     <see cref="Activity.Current" /> <see langword="null" /> for the rest of the calling method, and the caller's activity is current again
    ///     once the asynchronous method that started the span returns.
    /// </remarks>
    internal static Activity? StartProducerActivity(
        string name,
        ActivityKind kind,
        IEnumerable<KeyValuePair<string, object?>> tags,
        IEnumerable<ActivityLink>? links = null)
    {
        var current = Activity.Current;
        var parentContext = ResolveProducerParentContext();

        if (!StartsFreshTrace(current, parentContext))
            return ActivitySource.StartActivity(name, kind, parentContext, tags, links);

        Activity.Current = null;
        Activity? activity = null;

        try
        {
            activity = ActivitySource.StartActivity(name, kind, parentContext, tags, links);
            return activity;
        }
        finally
        {
            if (activity == null)
                Activity.Current = current;
        }
    }

    private static bool StartsFreshTrace(Activity? current, ActivityContext parentContext)
        => current != null && parentContext.TraceId != current.TraceId;

    private static bool HasFlowlyAncestorOrSelf(Activity activity)
    {
        for (var candidate = activity; candidate != null; candidate = candidate.Parent)
        {
            if (candidate.Source.Name == ActivitySourceName)
                return true;
        }

        return false;
    }
}

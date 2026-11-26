# Flowly.OpenTelemetry

OpenTelemetry metrics and traces for [Flowly](https://rasmustherkelsen.github.io/flowly/). Instruments message handlers, event handlers, submitters, dead letters, and jobs using the `messaging.*` semantic conventions.

## Setup

The quickest way — registers both metrics and traces in one call:

```csharp
builder.AddFlowlyOpenTelemetry();
```

To give the process a service name — the name Jaeger, Zipkin and other backends list it under, instead of `unknown_service:<process name>` — pass a default:

```csharp
builder.AddFlowlyOpenTelemetry("MyApp.Receiver");
```

The name is a default, not an override: when the standard OpenTelemetry configuration names the service, that wins, so a deployment can rename the process without a code change. Precedence: `OTEL_SERVICE_NAME` (a blank value counts as unset), then a `service.name` entry in `OTEL_RESOURCE_ATTRIBUTES`, then the name passed in code. Both are read from the host's `IConfiguration`, so environment variables, `appsettings.json` and command-line arguments all work.

To compose Flowly into an existing OpenTelemetry pipeline instead:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => metrics.AddFlowlyInstrumentation())
    .WithTracing(tracing => tracing.AddFlowlyInstrumentation());
```

## Metrics

All metrics use the meter name `"Flowly"`.

| Metric | Type | Description |
|---|---|---|
| `flowly.message.handler.received` | Counter | Messages received by handlers |
| `flowly.message.handler.succeeded` | Counter | Messages processed successfully |
| `flowly.message.handler.failed` | Counter | Messages that failed processing |
| `flowly.message.handler.retried` | Counter | Messages scheduled for retry |
| `flowly.message.handler.duration` | Histogram (ms) | Processing time per message |
| `flowly.message.submitter.sent` | Counter | Messages sent by submitters, including job messages queued with `QueueJob` |
| `flowly.message.handler.halted` | Counter | Stream handlers that halted after exhausting their in-process retries |
| `flowly.message.stream.partition.state` | Gauge | Current state of each stream partition owned by this process: `0` running, `1` waiting for an unresolved start position, `2` halted. Tagged `handler`, `messaging.destination.name`, `consumer` and `partition` (omitted for a non-partitioned stream) |
| `flowly.message.stream.partition.transitions` | Counter | Stream partition state changes, tagged like the state gauge plus `state=running\|waiting\|halted` (the state entered) |
| `flowly.message.stream.partition.dropped` | Counter | RabbitMQ partitioned streams: messages dropped because this process had no processing loop for their partition (a waiting partition, or a handover in progress), tagged `messaging.destination.name`, `consumer` and `partition`; a dropped message is delivered again from the stored position |
| `flowly.message.stream.partition.stand_downs` | Counter | RabbitMQ partitioned streams: times this instance kept its consumer closed for a cool-down after 3 consecutive automatic recreations that still left a partition waiting, so the broker could hand the partitions to another instance; tagged `messaging.destination.name` and `consumer` |
| `flowly.event.handler.received` | Counter | Events received by event handlers |
| `flowly.event.publisher.raised` | Counter | Events raised |
| `flowly.deadletter.pending` | Gauge | Pending dead-lettered messages |
| `flowly.job.failed` | Gauge | Jobs in the Failed state |
| `flowly.job.running` | Gauge | Jobs in the Started state |

Metrics carry `messaging.destination.name` and `messaging.system` attributes following OpenTelemetry semantic conventions.

## Traces

Each message sent with `IMessageSender`, `IMessageRecorder` or `IJobMessageSender.QueueJob` creates a span named `flowly.send {queueName}` with kind `Producer` and the attributes `messaging.system`, `messaging.destination.name`, `messaging.operation.type` and `messaging.message.id`. Raising an event creates `flowly.event.raise {topicName}` and a call creates `flowly.call {queueName}`. The trace context travels with the message, so for the first delivery the receiver's span is a child of the sender's span; on RabbitMQ and Azure Service Bus the span of a retry is a child of the previous attempt's handling span. The span of a batch or stream handler links to the senders' spans instead. For a job, `messaging.message.id` is the `JobId`, and the span covers the whole submission: the internal message that creates the job record is sent inside it and its own `flowly.send` span is a child of the job's span and follows its sampling decision, so a job is one trace. If that message cannot be sent, the job's span is marked as failed and the failure is counted in `flowly.message.submitter.failed` for the job queue as well; `flowly.message.submitter.duration` measures only the send of the job message itself.

Each message or event handled creates a span named `flowly.handle {queueName}` with kind `Consumer`. Attributes: `handler`, `messaging.system`, `messaging.destination.name`, `messaging.message.id`, `messaging.message.conversation_id`.

Implement `IOpenTelemetryTagsProvider` on a message, event, call or job contract to add your own tags to both the sending and the handling span. Batch and stream handlers are the exception: their span gets no custom tags.

## Documentation

**https://rasmustherkelsen.github.io/flowly/**

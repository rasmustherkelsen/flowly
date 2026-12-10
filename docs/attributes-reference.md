<img src="assets/flowly-logo.svg" alt="Flowly" height="48">

# Attributes Reference

A single-page index of every attribute Flowly ships. This is a quick-reference — for full examples, default-override syntax (`Configure()`), and behavioral detail, follow the linked section for each attribute.

## Handler-class attributes

Applied to a **handler** class (`MessageHandler<T>`, `BatchMessageHandler<T>`, `JobHandler<T>`, `EventHandlerBase<TEvent>`, `MessageStreamHandler<T>`, or `RecurringJobHandler`). Namespace: `Flowly`.

| Attribute | Purpose | Applies to | Default | Details |
|---|---|---|---|---|
| `[RetryPolicy(maxRetries, delaySeconds)]` | Retries on handler failure with a delay before re-publishing; after retries are exhausted the message dead-letters (or the job transitions to `Failed`) | `MessageHandler<T>`, `JobHandler<T>`, `EventHandlerBase<TEvent>`; opt-in on `BatchMessageHandler<T>` (redelivers the **entire batch** — handler must be idempotent); on `MessageStreamHandler<T>` retries run in-process on the same batch (no republish) and the handler halts consumption (holding the failed batch) once exhausted | 0 retries | [Retry Policy](../README.md#retry-policy), [Message Streaming](../README.md#message-streaming) |
| `[BatchProcessing(maxMessages, maxWaitTimeInSeconds)]` | Batch size and max wait time before a batch or stream handler flushes | `BatchMessageHandler<T>`, `MessageStreamHandler<T>` | — (required on batch; stream defaults to 100 / 10s) | [Batch handler](../README.md#batch-handler), [Message Streaming](../README.md#message-streaming) |
| `[StreamStartPosition(StreamStartPositionKind.First \| Last)]` | Sets `StartPosition` for the two constant-expressible positions (`Last` delivers only messages published after the handler attaches; with a registered checkpoint it is resolved to an offset and stored on the first run), as an alternative to setting `options.StartPosition` in `Configure`; `Offset`/`Timestamp` still require `Configure`. `Configure` wins if it also sets `StartPosition` | `MessageStreamHandler<T>` | — (no default; a start position is still required via this attribute or `Configure`) | [Message Streaming](../README.md#message-streaming) |
| `[MaxConcurrentCalls(n)]` | Caps how many messages this handler processes in parallel, per instance | Any handler class **except** `MessageStreamHandler<T>` — stream handling has no concurrent dispatch (a single sequential accumulate-then-handle loop), so on RabbitMQ prefetch for streams is always sized to `MaxMessagesBeforeProcessing` instead (InMemory has no prefetch concept) | 1 | [Queue configuration attributes](../README.md#queue-configuration-attributes) |
| `[LockDuration("hh:mm:ss")]` | How long a message stays locked while being processed | Any handler class | 5 minutes | [Queue configuration attributes](../README.md#queue-configuration-attributes) |
| `[DefaultMessageTimeToLive("d.hh:mm:ss")]` | Default TTL for messages on the handler's queue | Any handler class | 1 day | [Queue configuration attributes](../README.md#queue-configuration-attributes) |
| `[DeadLetterOnMessageExpiration(bool enabled)]` | Whether messages that exceed TTL are dead-lettered instead of discarded | Any handler class | `true` | [Queue configuration attributes](../README.md#queue-configuration-attributes) |

## Message & event contract attributes

Applied to a **message or event contract** class (not the handler). Namespace: `Flowly`.

| Attribute | Purpose | Applies to | Details |
|---|---|---|---|
| `[QueueName("name")]` | Overrides the auto-derived queue name for a message contract | Message contract class | [Queue name auto-generation](../README.md#queue-name-auto-generation) |
| `[EventName("name")]` | Overrides the auto-derived topic/exchange name for an event contract | Event contract class | [Event and subscription naming](../README.md#event-and-subscription-naming) |
| `[ProviderAffinity("providerName")]` | Pins a message/event contract to a specific registered provider when multiple providers are configured, overriding the default routing. Without it a contract goes, per capability (queue message, event, stream), to the first registered provider that supports that capability. The name is matched case-insensitively. Registration throws when the named provider is not registered or does not support the capability the contract is registered for | Message or event contract (class or struct) | [Multi-Provider](../README.md#multi-provider), [Multi-Provider guide](multi-provider.md) |
| `[StreamRetention(maxAgeSeconds, maxLengthBytes)]` | Sets retention limits — RabbitMQ's `x-max-age`/`x-max-length-bytes`, or the equivalent age/size trimming on InMemory's in-process log; omitting both means the stream grows unbounded (broker disk on RabbitMQ, process memory on InMemory — InMemory applies no extra default cap). On InMemory, `maxLengthBytes` is ignored when `EnableReferencePassing` is `true`. On Azure Event Hubs, retention is configured on the event hub: `maxLengthBytes` is ignored and logs a warning at startup, `maxAgeSeconds` is neither applied nor verified and logs an information message | Message contract consumed via `MessageStreamHandler<T>` or recorded via `IMessageRecorder` (RabbitMQ, InMemory, Azure Event Hubs) | [Message Streaming](../README.md#message-streaming) |
| `[StreamPartitions(count)]` | Divides the stream into `count` independent, ordered sub-logs (`count` must be at least 1 — the constructor throws `ArgumentOutOfRangeException` otherwise). RabbitMQ implements it via Super Streams with broker-coordinated Single Active Consumer rebalancing (genuine cross-instance scale-out); InMemory implements it for dev/test parity only — single-process, so no real scale-out benefit. On RabbitMQ the number of partition streams on the broker must equal `count`, or host startup fails (with `createTopology: true` missing partition streams are created first, so only a broker with more partitions fails); Flowly never deletes or re-creates partition streams, and changing `count` for a live stream is not supported. Azure Event Hubs maps the partitions onto the partitions of the event hub, which must have exactly the partition ids `0` to `count - 1` (checked at startup), and the instances sharing a consumer group share the partitions through the Azure Event Hubs SDK's own load balancing. Requires `IPartitionedStreamCapableMessageBusClient` | Message contract consumed via `MessageStreamHandler<T>` or recorded via `IMessageRecorder` (RabbitMQ, InMemory or Azure Event Hubs) | [Partitioned streams](../README.md#partitioned-streams) |

## Job-specific attributes

Namespace: `Flowly.Jobs`.

| Attribute | Purpose | Applies to | Details |
|---|---|---|---|
| `[RecurringJob("description", "cron")]` | Human-readable description and CRON schedule (5 or 6 field syntax) for a scheduled job. Optional `MaxRunMinutes` (default 30) and `StartGraceMinutes` (default 15): a run still running after the first, or not started that long after its trigger, is marked `Failed`; `0` keeps the default and a negative value throws at registration. `Configure` overrides both | `RecurringJobHandler` subclass | [Recurring Jobs](../README.md#recurring-jobs) |
| `[JobStartTimeout("timespan")]` | How long a queued job may wait for its handler to start; a job not started by then is marked `Failed` and its message is not run. Default `1.00:00:00` (1 day); must be greater than zero and at most 3650 days, cannot be turned off | Job message contract (`IJobMessage`) | [Job lifecycle](../README.md#job-lifecycle) |

---

See the [User Guide](../README.md) for the full reference, or the [Guides index](README.md) for quickstarts and other documentation.

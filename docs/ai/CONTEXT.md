# Flowly — AI Onboarding Context

This document gives an AI assistant the context needed to work effectively in the Flowly codebase.

---

## Project Identity

- **Solution file:** `Flowly.sln`
- **Public name:** Flowly
- **Target framework:** .NET 10.0
- **Language features:** Nullable reference types enabled, implicit usings enabled

---

## Repository Layout

```
/
├── Flowly/                          # Core abstractions and infrastructure
├── Flowly.AzureServiceBus/          # Azure Service Bus transport implementation
├── Flowly.AzureServiceBus.Aspire/   # .NET Aspire AppHost integration (emulator queue registration)
├── Flowly.RabbitMQ/                 # RabbitMQ transport implementation
├── Flowly.AzureEventHubs/           # Azure Event Hubs stream-only transport (IMessageRecorder, MessageStreamHandler<T>, [StreamPartitions], startup validation of the event hub; no queues, events, jobs or dead letters)
├── Flowly.InMemory/                 # In-memory transport (channels; no broker required)
├── Flowly.OpenTelemetry/            # OpenTelemetry metrics and traces
├── Flowly.Dashboard/                # Embedded ASP.NET Core middleware dashboard (management UI at /flowly); opt-in OAuth2/OIDC auth (OAuthAuthenticationOptions); viewer/submitter role and policy tiers — end-user setup guide for Entra ID/Google: docs/dashboard-authentication.md. The submit page offers message, event, call and job submitters; message stream submitters (`AddMessageRecorder<T>()`) and Flowly's internal messages (marker `IFlowlySystemMessage`, independent of the topology name resolver) are left out by `SubmitterDispatcher.IsOffered`, which the submitter list, the dispatch (404) and the `hasSubmitters` flag share. No fixed default port: embedded mode uses the host app's own Kestrel port; standalone (--dashboard) templates randomly assign one per instantiation (see below)
├── Flowly.Jobs/                     # Job tracking, CRON scheduling, job state DB
├── Flowly.Jobs.SqlServer/           # SQL Server backend for job state tracking
├── Flowly.Jobs.Postgres/            # PostgreSQL backend for job state tracking
├── Flowly.Jobs.SQLite/              # SQLite backend for job state tracking
├── Flowly.DeadLetters/              # Dead letter tracking core (ingestion, EF Core model)
├── Flowly.DeadLetters.SqlServer/    # SQL Server backend for dead letter tracking
├── Flowly.DeadLetters.Postgres/     # PostgreSQL backend for dead letter tracking
├── Flowly.DeadLetters.SQLite/       # SQLite backend for dead letter tracking
├── Flowly.MessageStreams/           # Built-in message stream checkpoint persistence core
├── Flowly.MessageStreams.SqlServer/ # SQL Server backend for message stream checkpoint persistence
├── Flowly.MessageStreams.Postgres/  # PostgreSQL backend for message stream checkpoint persistence
├── Flowly.MessageStreams.SQLite/    # SQLite backend for message stream checkpoint persistence
├── Flowly.ManagementApi/            # Opt-in operational HTTP surface (independent of Flowly.Dashboard); message stream checkpoint list/reset, stream partition list/resume and dead letter list/requeue/discard
├── Flowly.PowerShell/               # C# PowerShell module client for the Management API
├── Flowly.Tool/                     # dotnet CLI tool (queue discovery, code gen, message stream checkpoint ops)
├── Flowly.Templates/                # dotnet new flowly project templates
├── Samples/
│   └── AzureServiceBus/
│       └── Aspire/                  # Reference implementation using .NET Aspire
├── docs/
│   └── ai/
│       └── CONTEXT.md               # This file
└── README.md                        # End-user documentation (single source of truth)
```

---

## Fundamental Rule: API Access Only

**All access to Flowly must go through the public API layer.** Internal components such as `JobStateDataContext`, `DeadLetterDataContext`, and repository interfaces are internal and must never be accessed directly from consuming applications. Use the public service interfaces instead:

- Read job state → inject `IJobTrackingService`
- Manage dead letters → inject `IDeadLetterService`
- Send messages → inject `IMessageSender` or `IJobMessageSender`

Consuming applications must never take a dependency on `IDbContextFactory<JobStateDataContext>`, `IDbContextFactory<DeadLetterDataContext>`, `IDbContextFactory<MessageStreamCheckpointDataContext>`, `IJobStateRepository`, `MessageStreamCheckpointStoreRegistry`, or any other internal Flowly type.

---

## Core Concepts

### 1. Configuration (Flowly.Configuration) — the registration entry point

Everything is configured through a class that inherits `Configuration`. This class is discovered by `Flowly.Tool` at design time.

```csharp
public class MyFlowlyConfig : Configuration
{
    public override void Configure(IFlowlyBuilder builder)
    {
        builder
            .UseAzureServiceBus("AzureServiceBus")                       // transport
            .AddSqlServerJobStateTracking("JobsDb")                      // optional job DB
            .AddSqlServerDeadLetterTracking("DeadLettersDb")             // optional DLQ DB
            .AddMessageHandler<MyMsg, MyHandler>()
            .WithDeadLetterTracking()                                    // opt-in per handler
            .AddBatchMessageHandler<MyMsg, MyBatchHandler>()
            .AddRecurringJob<MyScheduledJob>()
            .AddMessageSubmitter<MyMsg>()
            .AddJobSubmitter<MyJobMsg>()
            .AddEventHandler<OrderPlaced, NotifyHandler>()               // fan-out event subscriber
            .AddEventSubmitter<OrderPlaced>();                           // enable publishing
    }
}
```

Registration happens in `Program.cs`:

```csharp
builder.AddFlowly<MyFlowlyConfig>();
```

#### Multiple providers and capability-aware routing

More than one transport can be registered. The first registered provider may be unnamed (it gets its transport's default name); every later provider, of any transport, needs an explicit `name`, and `name` is a separate argument from the connection (the first positional argument of `UseAzureServiceBus`, `UseRabbitMq` and `UseAzureEventHubs`), so it is passed as `name: "..."`. Routing is resolved at registration time, per capability (queue message, event, stream), by `ProviderNameResolver.Resolve<TCapability>(services, contractType)`:

1. `[ProviderAffinity("name")]` on the contract wins. The named provider must be registered and must implement the capability the registration needs, otherwise registration throws naming the contract, the capability and the registered providers with what each supports. The name is matched case-insensitively and `ProviderNameResolver` returns it as it was registered, so manifests, handler settings and dead letter settings always carry the registered spelling.
2. Without the attribute the contract goes to the **first registered provider that supports the capability**; registration order is the tie-breaker. If no registered provider supports it, registration throws with the same kind of message.

Consequences: with Azure Service Bus and RabbitMQ registered, stream contracts without an attribute go to RabbitMQ and everything else stays on Azure Service Bus; with Azure Service Bus and a stream-only provider (`Flowly.AzureEventHubs`) registered in either order, queue messages and events go to Azure Service Bus and streams go to the stream-only provider. A second unnamed registration throws (`TransportRegistrationHelper.ResolveProviderName` counts every registered provider regardless of transport), for example `.UseAzureServiceBus("AzureServiceBus").UseAzureEventHubs("EventHubs", name: "events")`; `[ProviderAffinity]` refers to that name. Provider names are case-insensitive (ordinal) everywhere: `MessageBusClientRegistry`, the topology creator registries, manifest lookups (`QueueRegistrationExtensions.GetManifest`), `QueueRegistrarHostedService`, health check names and CLI/Aspire discovery filters all ignore case (the internal `ProviderNames` helper holds the rule), and registering a provider whose name differs from an existing one only in case throws naming both spellings. A contract carrying `[StreamPartitions]` additionally needs a provider implementing `IPartitionedStreamCapableMessageBusClient`; that check is unchanged and has its own error message.

`IMessageBusClientRegistry.PrimaryProviderName` (and `RegisteredTransport.IsPrimary` / `ProviderQueueManifest.IsPrimary`) means the **first registered provider that supports queue-based messaging**; a stream-only provider is never primary. It is the fallback where there is no contract to route by: recurring jobs (execution-lane queue, scheduler, `StartRecurringJobMessageHandler`, `RecurringJobInvoker`), `DeadLetterService` when no ingestion setting names the queue or topic, and the primary-provider filtering in the Aspire integration and the `flowly` CLI queue discovery. See `docs/multi-provider.md`.

---

### 2. Message Handlers

The queue name is derived from the **message type**, not the handler. Place `[QueueName]` on the message contract, or rely on auto-generation (see section 6).

#### Regular (one message at a time)

```csharp
[MaxConcurrentCalls(5)]
[DefaultMessageTimeToLive("1.00:00:00")]
[LockDuration("00:05:00")]
[RetryPolicy(maxRetries: 3, delaySeconds: 30)]
public class MyHandler : MessageHandler<MyMessage>
{
    public override async Task Handle(IMessageContext<MyMessage> ctx)
    {
        var msg = ctx.Message;
        var ct  = ctx.CancellationToken;
        // Throw to trigger retry / eventual dead-letter. Return to complete.
    }
}
```

Register: `.AddMessageHandler<MyMessage, MyHandler>()`

To reject a message permanently (dead-letter immediately, skipping `[RetryPolicy]`), throw `MessageRejectedException(reason)` from the handler or a handler step, or register a domain exception with `AddFlowly<TConfig>(options => options.NonRetryable<TException>())` (subclasses included). Applies to message, event, call and job handlers; not to batch or stream handlers. The dead letter reason is the exception message; a job is failed with that reason instead.

To opt into dead letter tracking:
```csharp
builder.AddMessageHandler<MyMessage, MyHandler>()
       .WithDeadLetterTracking()
```

#### Batch (multiple messages at a time)

```csharp
[BatchProcessing(maxMessages: 100, maxWaitTimeInSeconds: 30)]
public class MyBatchHandler : BatchMessageHandler<MyMessage>
{
    public override async Task Handle(IBatchMessageContext<MyMessage> ctx)
    {
        foreach (var msg in ctx.Messages) { /* ... */ }
    }
}
```

Register: `.AddBatchMessageHandler<MyMessage, MyBatchHandler>()`

**Delivery semantics:** default is **at-most-once** — messages are acknowledged before `Handle` is called. If the handler throws, they are gone. Add `[RetryPolicy]` to opt in to at-least-once delivery; the entire batch is republished on failure. **Handler must be idempotent when `[RetryPolicy]` is used.** Batch handlers do not support dead letter tracking.

#### Job message handler (with state tracking)

```csharp
[MaxConcurrentCalls(5)]
[RetryPolicy(maxRetries: 3, delaySeconds: 60)]
public class MyJobHandler : JobHandler<MyJobMessage>
{
    public override async Task Handle(IJobMessageContext<MyJobMessage> ctx)
    {
        var jobId = ctx.JobId;                                  // the JobId QueueJob returned; same across retries
        var customProperties = ctx.Properties.CustomProperties; // set through QueueJob's customProperties
        await ctx.SaveState(new { Progress = 50 });             // persist custom JSON state
    }
}
```

`IJobMessageContext<T>` has `Message`, `JobId`, `Properties` (`MessageProperties`), `SubmittedBy`, `CorrelationId`, `CancellationToken` and `SaveState`. `SubmittedBy` and `CorrelationId` are default interface members read from `Properties` (`MessageProperties.SubmittedBy`, and `MessageProperties.CorrelationId` with an empty string as `null`); see "Job submitter and correlation id" below. `JobId` and `Properties` are default interface members, so implementations outside Flowly that do not declare them keep compiling: `Properties` defaults to `MessageProperties.Empty`, `JobId` throws `NotSupportedException` (an empty or random id would be silently wrong). `JobMessageContext<T>`, the context Flowly passes to handlers, implements both with the real values.

Register: `.AddJobHandler<MyJobMessage, MyJobHandler>()`

Job handlers support retry but NOT dead letter tracking. The job DB record is the failure artifact.

#### Call handler (RPC-style blocking request/response)

The message contract implements `IReturns<TReturn>`:
```csharp
public record ReturnMessage(string ReturnValue);
public record CallMessage(string Payload) : IReturns<ReturnMessage>;
```

Handler inherits `CallHandler<TMessage, TReturn>`:
```csharp
public class MyCallHandler : CallHandler<CallMessage, ReturnMessage>
{
    protected override Task<ReturnMessage> Handle(IMessageContext<CallMessage> ctx)
        => Task.FromResult(new ReturnMessage($"echo: {ctx.Message.Payload}"));
}
```

Register on the receiver: `.AddCallHandler<CallMessage, MyCallHandler>()`

Supports the same attributes and `Configure` overrides as `MessageHandler<T>` (retry policy, queue name, concurrency).

**Sender side** — override `InstanceName` and register a call submitter:
```csharp
// On the FlowlyConfiguration class (read by AddFlowly<T>, the Aspire AppHost and the CLI;
// only an inline AddFlowly(options => ..., builder => ...) sets options.InstanceName instead):
public override string? InstanceName => "my-service";  // required — used to name the reply queues

// In FlowlyConfiguration.Configure:
builder.AddCallSubmitter<CallMessage>();
// Optional per-submitter timeout (overrides FlowlyOptions.MessageCallTimeout default of 2 min):
builder.AddCallSubmitter<CallMessage>(opts => opts.Timeout = TimeSpan.FromSeconds(30));
```

Inject `IMessageCaller` and call:
```csharp
ReturnMessage response = await caller.Call<CallMessage, ReturnMessage>(new CallMessage("hi"), ct);
```

**Important:** Attributes on `TReturn` (`[QueueName]`, `[RetryPolicy]`, `[ProviderAffinity]`, etc.) are **silently ignored** on the reply path. They only apply if `TReturn` is also registered as a normal handler elsewhere.

**Call handler invariants — checklist for reviewing templates and skills:**

These are easy to miss because each is a small, separate piece of wiring; a solution can build and even run partially while one of them is missing. Use this list whenever auditing `Flowly.Templates` content or `.claude/skills/*` for call-handler correctness:

1. **Every project that calls `AddCallSubmitter<T>()` must set `InstanceName`.** `AddCallSubmitter` throws `InvalidOperationException` synchronously, at registration time, if `FlowlyOptions.InstanceName` is null/empty. This applies to the sender — but just as much to a Dashboard, an API project, or any other process that submits the call.
2. **`InstanceName` must be unique per process across the whole solution**, not per message type. It names the reply queues of that process, one per call queue it submits to (on each provider), so call messages with the same `[QueueName]` on one provider share one and call messages that only share a return type do not. `ITopologyNameResolver.ResolveReplyQueueName` builds the name: `{callQueue}-reply-{InstanceName}` with the default kebab-case resolver (`CallMessage` + `my-service` → `call-reply-my-service`), `call.reply.my.service` with `DotCaseTopologyNameResolver` (the instance name is lowercased and characters other than letters, digits and the separator become the separator). Two projects sharing a value collide. A project that already sets `InstanceName` for one call submitter reuses the same value for any other — don't add a second override.
3. **A message type with only a `CallHandler<T, TReturn>` registration (no `MessageHandler<T>`) cannot be submitted with `AddMessageSubmitter<T>()`.** Any project that needs to submit it — including a Dashboard's Submit panel — must use `AddCallSubmitter<T>()` instead, mirroring whatever the receiver registered.
4. **A Flowly Dashboard (standalone project or embedded) that should be able to submit a call message needs its own `AddCallSubmitter<T>()` + `InstanceName`**, exactly like a sender. Adding a call handler to a solution that already has a Dashboard, or adding a Dashboard to a solution that already has a call handler, are both easy to get half-wired — check both directions.
5. **ASB emulator (`CreateTopology = false`) needs every reply queue declared in `sbconfig.json`** — one per call queue and `InstanceName` that registers a call submitter for it (also when call messages share a return type), including the Dashboard's if it submits calls. Regenerate with `flowly azure-service-bus emulator-config --project <each project>`, never hand-edit.
6. **ASB + Aspire AppHost needs `azureServiceBus.AddFlowly(<project>)` called for every project with a call submitter**, not just the primary sender — otherwise that project's reply queues are never pre-registered and calls fail at runtime. Include the Dashboard project here too if it submits calls.
7. **Restarting a running ASB emulator / Docker Compose stack is disruptive** — a skill that just regenerated `sbconfig.json` should ask the user before restarting it, not do so automatically.
8. **Dashboard and ASP.NET Core sender projects with call submitters need `AddAspNetCoreInstrumentation()` for complete OTel traces.** When a project using `AddCallSubmitter<T>()` is an ASP.NET Core web app (has HTTP endpoints), `flowly.call` spans are automatically parented to the ambient HTTP request activity. If `AddAspNetCoreInstrumentation()` is missing from the `TracerProviderBuilder`, the HTTP parent span is never exported and Jaeger shows the trace as `(incomplete)`. Fix: add the `OpenTelemetry.Instrumentation.AspNetCore` package and chain `.AddAspNetCoreInstrumentation()` into `.WithTracing(...)`. Aspire solutions using `AddServiceDefaults()` already have this — no extra step needed. Worker-style projects (no HTTP listener) are not affected. The `flowlyapp` and `flowly` templates already scaffold this for every HTTP-hosting project (Sender, Dashboard, InMemory `App` with `--dashboard`, `flowly` without `--no-http`) whenever `--otel`/`--otel-export` is used.
9. **`AddCallSubmitter<T>()` also declares the call/request queue's topology at the submitter's own startup**, not just the reply queues — this eliminates a startup-order race where an early call published before the `CallHandler` process has ever run was silently dropped by RabbitMQ (default-exchange publish to a nonexistent queue) rather than delivered once the receiver started. This only changes runtime behavior when `CreateTopology = true` (RabbitMQ's default): the queue then exists regardless of which of the two processes starts first. Azure Service Bus is unaffected either way — `MessagingTopologyCreator.CreateTopology` already does a `QueueExistsAsync` check and skips creation when the queue is already there, so the two declarations never race, and in practice ASB queues are provisioned ahead of process launch anyway (emulator `sbconfig.json`, or the Aspire AppHost's `AddFlowly`/`WaitFor`). One caveat: if the `CallHandler` overrides `DefaultMessageTimeToLiveAttribute` or `DeadLetterOnMessageExpirationAttribute` away from their defaults, the submitter — which only knows the message contract, not the handler class — declares the queue with plain defaults instead; on RabbitMQ, whichever process starts second then hits a `PRECONDITION_FAILED` queue-argument mismatch rather than silently using the wrong TTL. Avoid those two attributes on a `CallHandler` unless both processes can somehow agree on the value.
10. **Reply queues are plain durable queues.** `AddCallSubmitter` registers the reply queue with `DeferredQueueRegistration.IsReplyQueue`, which `ProviderQueueManifest` keeps when the same reply queue is registered twice (a reply queue and a non-reply queue with the same name on one provider throw `InvalidOperationException` naming the queue and the provider), and `QueueRegistrarHostedService` turns into a `ReplyQueueDescription` (`IReplyQueueDescription`). `RabbitMqMessagingTopologyCreator` declares it durable with no arguments and no `.retry` queue, `.dlx` exchange or `.dead-letter` queue, but only when a passive declare on a separate channel reports `404 NOT_FOUND`: an existing reply queue is left as it is, because one created by an earlier version carries `x-dead-letter-exchange`, `x-dead-letter-routing-key` and `x-message-ttl` and redeclaring it without them would fail with `PRECONDITION_FAILED`. `RabbitMqRetryTopologyValidator` skips reply queues. Azure Service Bus, when `MessagingTopologyCreator` creates the queues (not on the emulator), creates a missing reply queue with the broker defaults (`new CreateQueueOptions(name)`) and never changes an existing one; the provisioning paths outside the host also read `IsReplyQueue` (emitted by `CommandLineParserHostedService` for host-based discovery too) and keep reply queues at the broker defaults — `Flowly.AzureServiceBus.Aspire` omits `.WithProperties(...)`, `flowly azure-service-bus bicep` emits `properties: {}`, `flowly azure-service-bus aspire-code` emits a plain `AddServiceBusQueue(...)`, and `flowly azure-service-bus emulator-config` (as well as the `flowlyapp` template and RPC sample `sbconfig.json`) emits plain emulator defaults (`DeadLetteringOnMessageExpiration: false`, `DefaultMessageTimeToLive: PT1H`, `LockDuration: PT1M`, `MaxDeliveryCount: 10`). Responses are consumed in receive-and-delete mode (`CallReturnQueueBackgroundService`), so a reply queue never needs retry or dead letter infrastructure.

#### Message stream handler (RabbitMQ, InMemory or Azure Event Hubs — append-only, replayable log)

`MessageStreamHandler<T>` requires the resolved provider's client to implement `IStreamCapableMessageBusClient` — `RabbitMqMessageBusClient` (real broker streams), `InMemoryMessageBusClient` (an in-process append-only log, `InMemoryStreamLog`) and `AzureEventHubsClient` (an event hub) all do. Registering against Azure Service Bus throws `InvalidOperationException` at registration time (eager check, not a lazy runtime check like `IEventCapableMessageBusClient`). See §14 for InMemory's stream internals.

A transport client can implement `IStreamCapableMessageBusClient` without `IMessageBusClient` (a stream-only transport): it hosts stream handlers and recorders, and registering a queue-based handler, submitter, call or recurring job, event handler or submitter, or a dead letter source, against it throws at registration time. `Flowly.AzureEventHubs` is the stream-only transport that ships with Flowly: it hosts `MessageStreamHandler<T>`, `IMessageRecorder` and `[StreamPartitions]`. See §15.1. The consumer name of a stream handler (`MessageStreamHandlerOptions.ConsumerName`, defaulting to the handler type name — the same value that keys a registered checkpoint) is passed to the transport as `MessageBusProcessorOptions.ConsumerName` when the stream processor or partitioned consumer is created; a transport may use it, for example as a broker-side consumer group: Azure Event Hubs reads through the consumer group with that name (`"$Default"` selects the default group), RabbitMQ and InMemory ignore it. The producing side calls `IStreamCapableMessageBusClient.CreateStreamSender`, whose default implementation delegates to `IMessageBusClient.CreateMessageBusSender`, so RabbitMQ and InMemory need no override.

```csharp
public class MyStreamHandler : MessageStreamHandler<MyMessage>
{
    public override void Configure(MessageStreamHandlerOptions options)
    {
        options.StartPosition = StartPosition.Last(); // required — no default, throws at registration if unset
        options.MaxMessagesBeforeProcessing = 100;
        options.MaxWaitTime = TimeSpan.FromSeconds(10);
    }

    public override async Task Handle(IMessageStreamContext<MyMessage> ctx)
    {
        foreach (var msg in ctx.Messages) { /* ... */ }
    }
}
```

Register: `.AddMessageStreamHandler<MyMessage, MyStreamHandler>()`

For the two constant-expressible positions, `[StreamStartPosition(StreamStartPositionKind.First)]` / `[StreamStartPosition(StreamStartPositionKind.Last)]` on the handler class is an alternative to setting `options.StartPosition` in `Configure` — `Offset`/`Timestamp` still require `Configure` (a timestamp is routinely computed relative to "now", which can't be a compile-time attribute argument). `Configure` wins if it also sets `StartPosition`, same precedence as `[BatchProcessing]`. `Configure` itself stays `virtual`, not `abstract` — making it `abstract` would force every handler happy with the attribute shortcut and default batch settings to write a no-op override just to satisfy the compiler.

`StartPosition.Last()` means "only messages published after the handler attaches" on every transport: RabbitMQ consumes at the next offset (non-partitioned: resolved once at start to a numeric `x-stream-offset` through the offset probe, so a resume after a lost connection never skips messages published during the outage, falling back to `x-stream-offset = "next"` when the probe cannot answer; on a stream that is receiving messages the probe can answer slightly low, so a short tail that already existed may be delivered; partitioned: `OffsetTypeNext` per partition), InMemory starts at the tail offset of the log (per partition on a partitioned stream), Azure Event Hubs reads from `EventPosition.Latest`. Apart from that tail, messages already in the stream are not delivered, and nothing is delivered until a new message is published. A registered `MessageStreamCheckpoint<T>` that holds a stored position still wins over `StartPosition`; `Last` is only the bootstrap value in that case, and with a registered checkpoint it is resolved to the tail offset and stored on the first run (see "Position persistence"), so messages published while the process was down are not skipped by a restart before the first batch. On a partitioned stream the start position is resolved again whenever a partition is newly assigned to the process, so with `Last` the messages published between the previous owner's revocation and the new activation are skipped, unless a checkpoint holds a position for that partition. This is a current limitation: the same happens after a lost connection (RabbitMQ reports the partition active again; Event Hubs initializes it again when the SDK cannot continue the read and loses or re-initializes the partition) and after any revoke and reassign, because no per-partition resume offset survives them and assignment belongs to the transport. Register a checkpoint (`UseMessageStreamCheckpoint<T>()` or hand-rolled) when no message may be skipped. The non-partitioned consumers (RabbitMQ, Event Hubs) resume from their own position after a lost connection and have no such gap, except when `Last()` could not be resolved at start and the connection is lost before the first delivery.

Retention limits go on the **message contract**, not the handler: `[StreamRetention(maxAgeSeconds: 604800, maxLengthBytes: 500_000_000)]`. Omitting both means the stream grows unbounded — on RabbitMQ that's broker disk; on InMemory it's process memory, and InMemory deliberately applies no extra default cap of its own (matches RabbitMQ's own unbounded-unless-configured behavior instead of inventing a second default). On InMemory, `MaxLengthBytes` is silently ignored when `InMemoryOptions.EnableReferencePassing` is `true` — reference-passed messages are never serialized, so there's no byte size to enforce; only `MaxAgeSeconds` applies in that mode. Azure Event Hubs retention is configured on the event hub: `MaxLengthBytes` is ignored with a startup warning and `MaxAgeSeconds` is neither applied nor verified.

`[RetryPolicy]` works, but with a different mechanism than every other handler: retries are an **in-process loop over the same in-memory batch** — messages are never re-published to the stream (which would permanently corrupt an immutable, replayable log). When retries are exhausted the handler **halts consumption of that queue (or partition)**: the stream offset never advances past the failed batch, a `Critical` log entry and `flowly.message.handler.halted` metric are emitted, and no further messages are processed. The runner **holds** the failed batch and its processor and applies backpressure: its buffer is bounded (capacity `MaxMessagesBeforeProcessing`), so the `ProcessMessage` delegate the transport awaits stops completing, the transport stops receiving and the broker keeps the rest of the stream — nothing is dropped and no per-message warning is logged. The partition stays halted until it is resumed in place (the internal `IStreamPartitionResumer.Resume(StreamPartitionKey)` re-runs the held batch with a fresh set of retries, moves the state back to `Running` and continues contiguously; a batch that fails again halts again), it is revoked or the process stops (a new owner or the next start replays from the stored position, including the poison batch). Resuming is an operator action only; nothing resumes automatically. There is no skip-and-continue and no dead letter tracking for stream handlers. **Acknowledgement and checkpoint failures are separate from handler failures:** once `Handle` has returned, `StreamPartitionRunner` completes the batch's messages and saves the checkpoint in separate steps, each with its own in-process retry loop (same `[RetryPolicy]` count and delay), and never runs the handler again for a batch it already handled. A step that still fails after the retries halts the partition like a handler failure, but the last error is a `StreamBatchAcknowledgementException` (the handler succeeded; completion or the checkpoint save failed; inner exception is the original) and a resume re-runs only the remaining completion and the save. Without `[RetryPolicy]` a single failing save halts the partition; a revoke, a stop or a restart still replays the batch from the stored position, so the handler sees it again then.

`MessageStreamHandlerOptions` does **not** inherit `HandlerQueueOptions` — `LockDuration`, `DeadLetterOnMessageExpiration`, `MaxRetries`/`RetryDelaySeconds` don't apply (no per-message peek-lock; retention replaces TTL; retry is in-process, not `Configure`-driven). It also has no `MaxConcurrentCalls` — the batch loop only ever handles one batch at a time, so on RabbitMQ the consumer's prefetch count is always sized to `MaxMessagesBeforeProcessing` automatically (batched messages aren't acked until the whole batch is handled, so prefetch must cover the full batch or the broker starves the accumulator down to one message per `MaxWaitTime` window). InMemory has no broker prefetch concept — its log simply holds everything not yet trimmed by retention. Azure Event Hubs reads through the SDK's prefetch, which is not exposed; the events it delivers are buffered per partition without a bound until the handler loop takes them.

**Offsets are not persisted across restarts by default.** `StartPosition` is re-evaluated fresh on every boot — avoid values computed relative to "now" (e.g. `StartPosition.Timestamp(DateTime.UtcNow - TimeSpan.FromHours(2))`), which never converge unless a checkpoint is registered. On InMemory there's also no cross-process sharing — the log exists only in the one process's memory, so it's gone entirely on restart, not just unindexed.

**Opt into restart-survival with `MessageStreamCheckpoint<TMessage>`** — two ways to get one registered, both feature-detected the same way (same pattern as Jobs/DeadLetters on the Dashboard):
- **Built-in**: install `Flowly.MessageStreams.SqlServer`/`.Postgres`/`.SQLite`, call `Add<Provider>MessageStreamPersistence(connection, name?, enableMigrations = true, configure?)` (first unnamed registration is the default store; a second unnamed one throws — same "first is default" rule transports use, generalized in `TransportRegistrationHelper.ResolveProviderName` to a plain `int registeredCount` so both share it), then `UseMessageStreamCheckpoint<TMessage>(name?)` (`Flowly.MessageStreams`) — no hand-written storage code.
- **Hand-rolled**: implement `InitializeCheckpoint`/`GetStreamPosition`/`SaveStreamPosition` against whatever storage you already have, and register it either via plain DI (`services.AddSingleton<MessageStreamCheckpoint<TMessage>, TImpl>()`) or the `AddMessageStreamCheckpoint<TCheckpoint>()` sugar (core `Flowly`, infers `TMessage` from `TCheckpoint`'s base type).

Once registered, `StartPosition` becomes a bootstrap value used only on the first run — and the first run's position is fixed up front: when `GetStreamPosition` returns `null`, `MessageStreamCheckpointHelper.ResolveStartPosition` asks the client's optional `IStreamStartOffsetResolver` (`Flowly.Transport`; `Task<long?> ResolveStartOffset(queueName, partition, startPosition, ct)`, detected with a type test on the registered client, not a member of `IStreamCapableMessageBusClient`) to resolve `Last` or `Timestamp` to the first offset consumption would deliver, then calls `SaveStreamPosition` once with that offset minus one and `MessageStreamCheckpointSaveContext.IsBootstrapSeed = true` before consuming (stored `-1` means "start at offset 0"; `First` and `Offset(n)` are not seeded; `Timestamp` is a chunk-granular lower bound, never too high). RabbitMQ resolves with a short AMQP probe consumer (no Stream protocol port; about 0.3 s extra on a first start with messages, about 1 s on an empty stream or partition); Azure Event Hubs resolves from the partition properties without consuming (`Last` is the last enqueued sequence number plus one, `0` for an empty partition; `Timestamp` only when it is later than the last enqueued event or the partition is empty, otherwise `null`; `First` and `Offset` exactly); InMemory resolves exactly from its log but rejects checkpoints. A resolver that returns `null` (inconclusive), throws, or a store that fails the seed save is logged as a warning, counted as `outcome=seed_failed` on `flowly.message.checkpoint.resolved` (other outcomes: `resumed`, `fresh`, `seeded`) and the handler starts with the configured `StartPosition`, storing the position after the first processed batch instead. A seed is written only when no position is stored: `MessageStreamCheckpointHelper` re-reads the position with `GetStreamPosition` just before the seed save and, when one exists by then, skips the seed and resumes at that position plus one (outcome `resumed`), and a store must honor `IsBootstrapSeed` itself by writing a seed only when no position is stored for the reader (a row created by `InitializeCheckpoint` without a position counts as none) and never overwriting one, as one atomic conditional operation, because a seed can complete late after the reader has started and saved a higher position; a save without the flag always overwrites. The built-in `EfCoreMessageStreamCheckpoint<TMessage>` does this for all three backends with an update that requires an empty position plus an insert whose unique key conflict is treated as already stored. A checkpoint implementation must therefore accept a `SaveStreamPosition` without a processed batch and a negative position, and return a stored `-1` as `-1`; the stored position — keyed by `ConsumerName` (`MessageStreamHandlerOptions.ConsumerName`, defaults to the handler type name) and `Partition` (`null` for a non-partitioned stream, the owning partition index otherwise) — takes over afterwards. **Every stream transport except InMemory** supports checkpoints (RabbitMQ and Azure Event Hubs; the built-in EF Core store contains no transport-specific code, and on Azure Event Hubs the stored position is the partition's event sequence number): registering a checkpoint against an InMemory-backed stream throws `InvalidOperationException`, checked symmetrically since `UseMessageStreamCheckpoint<TMessage>()` can be called before or after `AddMessageStreamHandler<TMessage, THandler>()` — each entry point catches the case where the other was registered first, so either order is safe for the built-in path (the plain hand-rolled `AddSingleton` escape hatch registered after the handler is instead rejected at host startup, before the stream starts consuming). Flowly does not coordinate exclusive checkpoint-store access across processes; running more than one instance of the same non-partitioned handler against a shared store is unsupported and documented, not enforced. **Implementations must be thread-safe**: since the checkpoint is a process-lifetime singleton, a partitioned stream calls into the same instance concurrently from every partition's independent processing loop (never twice for the same `(ConsumerName, Partition)`, but across different ones, yes) — inject `IDbContextFactory<T>` rather than a `DbContext` directly, not just for thread safety but because a constructor-injected `DbContext` (normally `Scoped`) captured into a singleton is a DI captive-dependency bug. The built-in `EfCoreMessageStreamCheckpoint<TMessage>` follows this same rule.

**Partition state model** (`Flowly/MessageInfrastructure/StreamPartitions/`, internal): every partition this process owns (a non-partitioned stream is one partition with `Partition = null`) has a `StreamPartitionState` — `Running` (a processing loop exists), `Waiting` (the start position could not be resolved, so no loop exists yet) or `Halted` (retries exhausted) — plus the last error (message, exception type, time) and the time of the last state change, keyed by `(QueueName, ConsumerName, Partition)` in the singleton `StreamPartitionStateRegistry` (`IStreamPartitionStateRegistry` to write, `IStreamPartitionStateReader` to read; `Flowly.ManagementApi` has `InternalsVisibleTo` for the read side). The states are maintained only by the shared services, never by transport code, which keeps reporting assigned/revoked as before: `StreamPartitionStateReporter` is created per handler registration; `StartPartitionLoop` (partitioned) and the non-partitioned service's startup record `Running` and hand the runner a `StreamPartitionStateSession`; the runner records `Halted` next to `RecordHalted` and `Running` again when the held batch is resumed; the `resolveStartPosition` delegate in `PartitionedMessageStreamProcessingBackgroundService` records `Waiting` (with the exception) when resolution throws and no loop is running for that partition (a cancellation by shutdown is not recorded), except for a consumer implementing the internal `IStartPositionRetryingConsumer` (RabbitMQ, which retries inside a bounded window): there the service records `Waiting` when the consumer raises `StartPositionResolutionExhausted` at the end of the window and not for a failed attempt that a later one absorbs, and the next `PartitionAssigned` records `Running`; `PartitionRevoked` removes the entry, also for a halted or waiting partition that has no runner, and `StopAsync` removes the registration's entries. A session only updates the entry it started, so a revoked or replaced loop cannot overwrite its successor. The last error is kept when a partition returns to `Running`. The registry is written on transitions only; a processed batch never touches it. The registry observes; the one transition the runner drives itself is `Halted` to `Running` on a resume. A halted runner stays registered in the `StreamPartitionResumeRegistry` (`IStreamPartitionResumeRegistry` to register, `IStreamPartitionResumer` to resume by `(QueueName, ConsumerName, Partition)`; registered next to the state registry; `Flowly.ManagementApi` has `InternalsVisibleTo`) for the lifetime of its `Run`. Metrics (`flowly.message.stream.partition.state` gauge, values `0` running / `1` waiting / `2` halted, read from the registry by `HandlerInstrumentation`; `flowly.message.stream.partition.transitions` counter via `IHandlerInstrumentation.RecordStreamPartitionTransition`, tagged `state=running|waiting|halted`; both tagged `handler`, `messaging.destination.name`, `consumer` and, for a partitioned stream, `partition`) and the health check `builder.AddMessageStreamHealthCheck(name = "flowly-message-streams", failureStatus = null, tags = ["message-streams"])` (core `Flowly`, public `IFlowlyBuilder` extension, works for every stream transport; reports `failureStatus`, `Unhealthy` by default, while any owned partition is `Halted` or `Waiting`, healthy otherwise, with the failing partitions in the result data) are the operator-facing views. `MessageStreamProcessingBackgroundService` (non-partitioned) retries a failed start position resolution itself: it logs a warning, records `Waiting` (partition `null`) with the exception, waits with a fixed delay doubling from 1 s up to 30 s (not configurable, driven through an optional `TimeProvider` constructor parameter in tests) and retries until it succeeds or the host stops, then records `Running`; a failure creating the stream processor still faults the service. On RabbitMQ the transport recovers a waiting partition (bounded retry, then recreation of the consumer), see the partitioned stream consumer section; a recreation revokes every partition's loop, which cancels a held runner of a halted partition, so that partition replays from the stored position and halts again.

**Operator control of partitions** (`Flowly.ManagementApi/MessageStreams/`, `Flowly.PowerShell`): `ListStreamPartitionsManagementAction` (`GET {BasePath}/message-streams/partitions?queue=&consumer=&partition=&state=`, Read) reads `IStreamPartitionStateReader`; `ResumeStreamPartitionManagementAction` (`POST {BasePath}/message-streams/partitions/resume` with `{ queueName, consumerName, partition }`, Write) resumes through `IStreamPartitionResumer` and answers `204`, `404` (this instance does not own the partition), `409` (not `Halted`; a `Waiting` partition has no loop and is retried automatically) or `400` (blank queue or consumer, or an unknown `state` filter), as problem details. They are runtime control actions on the live consumer, not checkpoint store actions: each instance lists and resumes only the partitions it owns, nothing is signalled between instances and the operator addresses the instance that owns the partition. They are mapped by `UseFlowlyManagementApi()` when both internal services are in DI, which `AddFlowly` guarantees through `StreamPartitionStateRegistry.GetOrCreate`, so an instance without stream handlers lists nothing. Cmdlets: `Get-FlowlyMessageStreamPartition` (`-QueueName`, `-ConsumerName`, `-Partition`, `-State`) and `Resume-FlowlyMessageStreamPartition` (`-QueueName`, `-ConsumerName`, `-Partition`; `SupportsShouldProcess`, `ConfirmImpact.High`; binds by property name so `Get-... -State Halted | Resume-...` works). There is no action that retries a waiting partition sooner.

**Dead letter actions** (`Flowly.ManagementApi/DeadLetters/`, `Flowly.PowerShell`): `ListDeadLettersManagementAction` (`GET {BasePath}/dead-letters?queue=&provider=&subscription=&status=&messageId=&skip=&take=`, Read), `RequeueDeadLetterManagementAction` (`POST {BasePath}/dead-letters/requeue` with `{ messageId, requeuedBy, messageBody }`, Write; `messageBody` is the optional replacement body, see "Requeue with a replacement body" below; the authenticated caller's identity wins over `requeuedBy`, which is stored only when the caller has none (API key); the identity comes from `HttpContext.User` through the internal `CallerIdentityResolver` and the configured `ManagementApiAuthMode`: `Identity.Name` for host policies; `Identity.Name`, then `sub`/`NameIdentifier`, then `azp` for OAuth2; nothing for an API key, whose principal carries only role claims; cut to 200 characters; never from a header) and `DiscardDeadLetterManagementAction` (`POST {BasePath}/dead-letters/discard` with `{ messageId }`, Write). All three call the public `IDeadLetterService` (`QueryDeadLetters`, `Requeue`, `Discard`), resolved per request because the service is scoped, and add no logic of their own beyond validating the request and mapping it onto a `DeadLetterQuery` (the database filters, orders newest `DeadLetteredAt` first with `MessageId` as tie-breaker, and pages; only the requested page is loaded). `Flowly.ManagementApi` takes a project reference on `Flowly.DeadLetters`, like `Flowly.MessageStreams` and the Dashboard, and maps the actions only when `IServiceProviderIsService` says `IDeadLetterService` is registered (`Add<Provider>DeadLetterTracking` or `Add<Provider>DeadLetterTrackingClient`; the service is scoped, so it is never resolved from the root provider). The response is the internal `DeadLetterResponse` (the `IDeadLetter` fields with `DeadLetteredAtUtc`/`RequeuedAtUtc`, `status` as `Pending` or `Requeued`, plus `bodyReplaced`, `replacementMessageBody` and `providerName`; all three are trailing parameters with defaults so the record stays source compatible), not the EF entity. The message id is in the body, not the route, because broker-assigned ids are free-form strings. Requeue and discard answer `204`; `404` for `KeyNotFoundException` (unknown id); `409` for `DeadLetterStatusConflictException` (not `Pending`, including a concurrent requeue or discard that won the race), with the service message as problem detail; `400` for a blank id, a rejected `messageBody` (`InvalidReplacementMessageBodyException`), an unknown `status` or an out-of-range `skip`/`take` (`take` 1 to 1000). A broker failure while requeuing is not caught and surfaces as the host's standard `500`, leaving the dead letter `Pending`. Cmdlets: `Get-FlowlyDeadLetter` (`-QueueName`, `-ProviderName`, `-SubscriptionName`, `-Status`, `-MessageId`, `-Skip`, `-First`) (a request without `take` is answered with a page of `DeadLetterQuery.DefaultTake`, 100; the cmdlet without `-First` therefore pages through the list itself with `FlowlyApiClient.ListAllDeadLetters`, pages of 1000 advancing `skip` until a short page, while `-First` sends one request with that `take`), `Submit-FlowlyDeadLetter` (requeue; `-MessageId`, `-RequeuedBy`, `-MessageBody`, which is deliberately not bound from the pipeline so a piped dead letter never sends its own stored body; `FlowlyApiClient.RequeueDeadLetter` takes it as a trailing optional parameter) and `Remove-FlowlyDeadLetter` (discard; `-MessageId`); the two Write cmdlets use `SupportsShouldProcess`, `ConfirmImpact.High` and bind `MessageId` by property name, so `Get-FlowlyDeadLetter -Status Pending | Submit-FlowlyDeadLetter` works.

**OpenTelemetry** for checkpoints (`flowly.message.checkpoint.saved`/`.save.failed`/`.resolved`) is recorded once, in `MessageStreamCheckpointHelper` — the shared call site every checkpoint (built-in or hand-rolled) passes through — not inside any specific `MessageStreamCheckpoint<T>` implementation.

**Operational reset**: `flowly message-stream list-checkpoints|reset-checkpoint` (`Flowly.Tool`, direct DB connection) and the Flowly Management API's `message-streams/checkpoints` actions (`Flowly.ManagementApi`, HTTP, feature-detected) both go through the same `MessageStreamCheckpointAdmin` helper in `Flowly.MessageStreams`. A reset only takes effect on that handler's next restart — `StartPosition` is resolved once at boot.

**Management API registration** (`Flowly.ManagementApi`): `services.AddFlowlyManagementApi(options => ...)` plus `app.UseFlowlyManagementApi()` (an `IEndpointRouteBuilder` extension). Exactly one authorization mode must be configured in `options` — `RequireApiKey(...)`, `UseOAuth2(...)` (Entra ID client-credentials; matches `roles` and `scp` claims) or `RequireAuthorizationPolicies(...)` — otherwise startup throws. Routes live under `ManagementApiOptions.BasePath`, an OpenAPI discovery document is served at `{BasePath}/openapi.json`, and capabilities are feature-detected from DI (the checkpoint actions appear only when a message stream persistence store is registered; the stream partition list/resume actions appear when the stream partition state and resume services are registered, which `AddFlowly` does; the dead letter list/requeue/discard actions appear when `IDeadLetterService` is registered, detected with `IServiceProviderIsService` because the service is scoped). New capabilities are added as `IFlowlyManagementAction` implementations and must be mirrored by a `Flowly.PowerShell` cmdlet in the same change. `Flowly.PowerShell` is distributed only as a NuGet package on nuget.org (no PowerShell Gallery); users install it with PSResourceGet (PowerShell 7.4+): `Register-PSResourceRepository -Name NuGetGallery -Uri https://api.nuget.org/v3/index.json`, `Install-PSResource Flowly.PowerShell -Repository NuGetGallery` (`-Prerelease` for prereleases), `Import-Module Flowly.PowerShell`. PSResourceGet extracts the package as is, so the package root must hold `Flowly.PowerShell.psd1` (named like the package id, otherwise `Import-Module <name>` cannot find it) and `Flowly.PowerShell.dll` next to it (`IncludeBuildOutput` is false and the project packs the build output at the root instead of `lib/`).

**Partitioning** — `[StreamPartitions(count)]` on the message contract divides a stream into `N` independent, ordered sub-logs. Requires `IPartitionedStreamCapableMessageBusClient`; RabbitMQ (Super Streams, broker-coordinated Single Active Consumer rebalancing — needs the `RabbitMQ.Stream.Client` package, pulled in automatically) InMemory (parity/local-dev only, no cross-instance scale-out since InMemory is single-process) and Azure Event Hubs (the hub's partitions `0` to `n-1`, ownership balanced by the Azure Event Hubs SDK across the instances that share a consumer group and a `partitionOwnershipContainer`) all implement it; Azure Service Bus doesn't. Flowly does not implement its own cross-instance partition-assignment protocol — each transport owns ownership/rebalancing natively, and Flowly runs one independent accumulate-batch-and-retry loop per partition currently owned by this process, so a halted partition only holds that partition (on Event Hubs and RabbitMQ a halted partition keeps its ownership until a rebalance moves it when an instance joins, and the new owner delivers the poison batch again). `IMessageStreamContext<T>.Partition` reports which partition a batch came from. Recording takes an optional partition key: `IMessageRecorder.Record(msg, ct, partitionKey: key)` — same key always routes to the same partition; omit for round-robin. Checkpointing composes unchanged, keyed by `(ConsumerName, Partition)` as above. The RabbitMQ consumer is verified against a live broker (see `docs/ai/message-streaming-verification.md`, "RabbitMQ Super Streams", for the versions and what was covered): a rebalance or crash replays at most the batch that was in flight per affected partition, so handlers must be idempotent; `StartPosition` only applies until the first batch of a partition is saved; the broker's `stream.advertised_host`/`stream.advertised_port` must be reachable by the client unless the AMQP host is loopback.

---

### 3. Sending Messages

#### Simple message send

Inject `IMessageSender`:

```csharp
await messageSender.Send(new MyMessage { ... });
```

Register the submitter so the queue is tracked: `.AddMessageSubmitter<MyMessage>()`

Every sender (`Send`, `Record`, `RaiseEvent`, `Call`, `QueueJob`) takes an optional trailing `IReadOnlyDictionary<string, string>? customProperties` (on `Record` after `partitionKey`); see "Custom message properties" below. Every sender runs the registered send steps for the message before it leaves the process; see "Handler Steps and Send Steps" under Retry Policy.

#### Custom message properties

Application-defined string key/value pairs that travel with a message, set through the `customProperties` parameter of `IMessageSender.Send`, `IMessageRecorder.Record`, `IEventSender.RaiseEvent`, `IMessageCaller.Call` and `IJobMessageSender.QueueJob`, and read on the receiving side from `MessageProperties.CustomProperties` (an `init` property of the record, defaulting to `CustomMessageProperties.Empty`, never `null`; the positional constructor is unchanged). Design decided with the maintainer: optional trailing parameter (not an ambient scope), strings only, receiver reads it on `MessageProperties` (so `IReceivedMessage.Properties`, the handler contexts and `HandlerStepContext.Properties` all see it). Handler contexts expose it as `Properties`: `IMessageContext<T>` (message and call handlers), `IJobMessageContext<T>` (job handlers), `IEventContext<T>`, and, as a list parallel to `Messages`, `IBatchMessageContext<T>` and `IMessageStreamContext<T>` (built from `receivedMessage.Properties` in `StandardMessageHandlingStrategy`, `CallMessageHandlingStrategy`, `JobMessageHandlingStrategy`, `EventHandlerBackgroundService`, `BatchProcessingBackgroundService` and `StreamPartitionRunner`).

- **Rules live in `Flowly.Transport.CustomMessageProperties`** (public, because `Flowly.AzureServiceBus` has no `InternalsVisibleTo`): `IsReserved(key)`, `Validate(properties, paramName)` and `Read(nativeProperties)`. Reserved: the `flowly-` prefix (`FlowlyMessageProperties.ReservedPrefix`, case-insensitive), `traceparent` and `tracestate`. The submitters (`MessageSubmitter`, `EventSubmitter`, `CallSubmitter`, `JobSubmitter`) call `Validate` first, before the send steps run and before anything is sent; a reserved or empty key or a `null` value throws `ArgumentException` naming the `customProperties` parameter.
- **Sending**: each transport's `IMessageBusSender` writes `MessageProperties.CustomProperties` as RabbitMQ headers (`RabbitMqMessageBusSender`, `RabbitMqEventPublisher`), Service Bus `ApplicationProperties` (`MessageBusSender.CommonSend`), Event Hubs `EventData.Properties` (`EventHubsStreamSender`) or the InMemory envelope `ApplicationProperties` (`InMemoryMessageBusSender.BuildEnvelope`). InMemory's own keys are `flowly-` prefixed (`InMemoryConstants.CorrelationIdKey`, `SessionIdKey`, `ReplyToKey`) so a custom key cannot collide with them.
- **Receiving**: every receive mapper fills `CustomProperties` through `CustomMessageProperties.Read`, which keeps string and UTF-8 `byte[]` values and drops reserved keys and non-text values (the integer retry count, broker-set numbers). RabbitMQ also drops the broker-set `x-first-death-*` / `x-last-death-*` headers (`RabbitMqCustomProperties`). Covered receive paths: `ServiceBusReceivedMessagePropertiesMapper`, `RabbitMqReceivedMessage` (typed, untyped and stream), `RabbitMqBatchReceivedMessage`, the partitioned RabbitMQ stream message, `EventHubsReceivedMessage`, `InMemoryReceivedMessage.BuildProperties` (queues and the stream log).
- **Preservation**: retries (`MessageProcessingBackgroundService`, `BatchProcessingBackgroundService`, `EventHandlerBackgroundService`) republish `receivedMessage.Properties with { RetryCount, ScheduledEnqueueTime }`, so the bag is carried. A dead letter requeue re-sends the stored raw application properties (`SendRawMessage`), which contain the pairs. A call handler's reply is built from a fresh `MessageProperties` and carries nothing. Stream handlers retry in-process and never republish.
- **Not authenticated**: anyone who can publish can set any value; never treat it as proof of identity without a signature.

#### Job submission (returns a trackable JobId)

Inject `IJobMessageSender`:

```csharp
var jobId = await jobSender.QueueJob(new MyJobMessage { ... }); // returns JobId
```

Register: `.AddJobSubmitter<MyJobMessage>()`

#### Job submitter and correlation id

`IJobMessageSender.QueueJob(message, JobSubmitOptions, cancellationToken)` (second overload, next to `QueueJob(message, cancellationToken, customProperties)`) records who submitted a job and which batch it belongs to. `JobSubmitOptions` (`Flowly.Jobs`, sealed, init-only): `CorrelationId` (max `CorrelationIdMaxLength` = 128, printable ASCII only because RabbitMQ limits the correlation id to 255 bytes), `SubmittedBy` (max `SubmittedByMaxLength` = 256), `CustomProperties`. `null` means not set; empty, whitespace, too long, (submitter) control characters (PostgreSQL rejects `\0` in text) or (correlation id) non-printable-ASCII throws `ArgumentException` (param `jobSubmitOptions`) before the send steps run or anything is sent (`JobSubmitValues` in `Flowly.Jobs.Senders`); values are never shortened. Both `JobSubmitter.SubmitJob` overloads are non-async entry methods that validate and read the identity provider, then return the async submission, so these exceptions (and invalid custom properties on the old overload, which used to fault the task) are thrown by the call itself, not by the returned task. The interface overload has a default implementation that forwards to the other overload when neither value is set and throws `NotSupportedException` otherwise, so external implementations keep compiling. `QueueJob(message, default)` is ambiguous (CS0121) since the overload exists.

- **Storage**: nullable `Job.SubmittedBy` (256) and `Job.CorrelationId` (128), indexes (`SubmittedBy`, `Created`) and (`CorrelationId`), in the same migration as `EndedAttempt`/`StartBefore` (`EndedAttemptStartBeforeSubmitter`, all three backends). Both travel as optional trailing fields of `FlowlysysCreateJobStateMessage`; `JobStateRepository.CreateJobState` stores a value only when it passes the same rules as the sender (`JobSubmitValues.NullIfInvalidSubmittedBy` / `NullIfInvalidCorrelationId`), so a forged or foreign message cannot make the insert fail on these columns, and stores `null` otherwise. `Job` takes its `[MaxLength]` from `JobSubmitOptions.SubmittedByMaxLength` / `CorrelationIdMaxLength`. No group table and no JSON column: job rows are created asynchronously, so concurrent trackers would race to create a group row, and arbitrary JSON keys cannot be indexed the same way on every backend. A group is (`CorrelationId`, `JobTypeName`). An older tracker drops both fields during a rolling upgrade: upgrade trackers first.
- **Transport**: the correlation id is the existing `MessageProperties.CorrelationId` (job messages sent an empty one before), mapped to the native correlation id by every transport. The submitter is the `init` property `MessageProperties.SubmittedBy`, sent as the reserved `FlowlyMessageProperties.SubmittedBy` (`flowly-submitted-by`) by RabbitMQ (header, read from string or UTF-8 bytes), Azure Service Bus (application property) and InMemory (envelope property). Retries republish `Properties with { ... }` and keep both.
- **Submitter identity provider**: `IJobSubmitterIdentityProvider.GetSubmittedBy()` (public, synchronous) supplies `SubmittedBy` when the caller passes none, for both `QueueJob` overloads; an explicit value wins and the provider is then not called. `JobSubmitter` takes it optionally (`GetService` in `AddJobSubmitter`) and calls it in the non-async `SubmitJob` entry before the first await, so `Task.WhenAll` over many calls reads `HttpContext` on the caller's thread only (`Parallel.ForEachAsync` is not safe). A blank, too long or control-character provider value throws `InvalidOperationException`. `builder.AddJobSubmitterIdentity(Func<IServiceProvider, ClaimsPrincipal?> currentUser, Func<ClaimsPrincipal, string?>? identify = null)` (`JobSubmitterIdentityRegistrationExtensions`) registers the internal `ClaimsJobSubmitterIdentityProvider` as a singleton, replacing an earlier provider; `currentUser` gets the root service provider (apps pass `services => services.GetRequiredService<IHttpContextAccessor>().HttpContext?.User`). A missing or unauthenticated user gives `null` without calling `identify`; the default `identify` is the `ClaimTypes.NameIdentifier` claim, then `sub` (claim mapping off), never `Identity.Name`. No ASP.NET Core reference in `Flowly.Jobs`, which would force the ASP.NET Core runtime on every worker.
- **Handlers** read `IJobMessageContext<T>.SubmittedBy` / `.CorrelationId` and pass them on explicitly to child jobs; there is no ambient context. Recurring jobs have neither value.
- **Queries** by submitter and correlation id: see "Job queries" under Job State Tracking below.
- **User-facing guidance** (README "Submitter and correlation id"): the submitter must be unique and never reused (not e-mail, UPN or `preferred_username` when filtering, never a display name; Entra ID `sub` differs per app registration, use `oid` when several applications share a tracker; case sensitivity differs per database); one correlation id per batch; no user in SignalR hubs, interactive Blazor, work after the request, hosted services and job handlers; the submitter is not authenticated, may be personal data and is kept until retention removes the job.

#### Recording onto a message stream (RabbitMQ, InMemory or Azure Event Hubs)

Inject `IMessageRecorder`:

```csharp
await messageRecorder.Record(new MyMessage { ... });
```

Register: `.AddMessageRecorder<MyMessage>()`. Without `[ProviderAffinity]` the contract routes to the first registered stream-capable provider (RabbitMQ, InMemory or Azure Event Hubs). Throws `InvalidOperationException` at registration time if no registered provider supports streams, or if `[ProviderAffinity]` names one that does not.

**Streams and queues never share a name on one provider.** `QueueAndStreamNameRegistry` (internal, one per service collection, `GetOrCreate`) records every name a registration uses with its provider and kind: streams from `AddMessageRecorder` and `AddMessageStreamHandler` (partitioned or not), queues from `AddMessageSubmitter`, `AddCallSubmitter` (call queue and reply queue), `AddJobSubmitter`, `AddRecurringJob` (execution lane) and every handler registered through `AddMessageProcessor` (message, batch, call and job handlers). A stream and a queue with the same name (case-insensitive) on the same provider (case-insensitive) throw `InvalidOperationException` at the second registration, whichever comes first, naming both registrations and the provider; handlers are named as `handler <THandler> for <TMessage>`. Reason: `StreamQueueManifest` marks names, not registrations, so RabbitMQ and InMemory would treat the queue as a stream (on InMemory `InMemoryBroker.EnqueueOrAppend` appends a job or call to the stream log: jobs never run, calls get no reply). Two queues or two streams with the same name are unaffected, and so is the same name on two different providers. `AddMessageRecorder<T>()` returns early when an `IMessageSubmitter<T>` exists (and `AddMessageSubmitter<T>()` likewise), so a recorder and a message submitter for the same type are not checked: the first registration decides whether `T` is a stream or a queue. Event subscriptions are not part of the check (their queue names are transport-specific, `{exchange}.{subscription}` on RabbitMQ).

---

### 4. Events (Fan-Out)

Events differ from messages: every subscribed handler receives a copy (fan-out). Use events when multiple services need to react to the same occurrence.

#### Subscribing to an event

Inherit `EventHandlerBase<TEvent>` and override `Handle`. The event name is derived from the type name (PascalCase → kebab-case, trailing `Event` stripped). Override with `[EventName("name")]`.

```csharp
public class NotifyHandler : EventHandlerBase<OrderPlaced>
{
    public override async Task Handle(IEventContext<OrderPlaced> eventContext, CancellationToken ct)
    {
        var order = eventContext.Event;
        // ...
    }
}
```

Register: `.AddEventHandler<OrderPlaced, NotifyHandler>()`

Multiple handlers on the same event type register independently — each gets its own subscription/queue.

**Dead letter tracking for event subscribers** is supported and opt-in per subscriber:

```csharp
builder.AddEventHandler<OrderPlaced, NotifyHandler>()
       .WithDeadLetterTracking()
```

Requeuing an event subscription dead letter re-publishes the event to the topic with a `flowly-target-subscription` application property set to the originating subscription name. Each subscription's filter rule only accepts messages without this property (normal events) or messages targeting it specifically — so only the originating subscriber receives the requeued message.

#### Publishing an event

Inject `IEventSender`:

```csharp
await eventSender.RaiseEvent(new OrderPlaced { OrderId = id });
```

Register the submitter: `.AddEventSubmitter<OrderPlaced>()`

#### Event naming

| What | Rule |
|---|---|
| Topic / exchange name | Derived from event type: PascalCase → kebab-case, strip trailing `Event` (`OrderPlacedEvent` → `order-placed`) |
| Subscription / queue name | Derived from handler type: PascalCase → kebab-case (`NotifyHandler` → `notify-handler`) |
| Override | `[EventName("custom-name")]` on the event type |

#### Subscription name uniqueness across services

The subscription name is derived solely from the **handler class name**. Two services that both define a class called `OrderProcessedEventHandler` derive the same subscription name (`order-processed-event-handler`) and share a single subscription — only one service receives each event. Flowly cannot detect this collision because the services are deployed independently. Each subscriber service must use a handler class name unique across all services. Convention: prefix with the service or domain context (`FinanceOrderProcessedEventHandler`, `NotificationOrderProcessedEventHandler`, etc.).

#### Transport behaviour

- **Azure Service Bus:** One topic per event type. One subscription per handler. Each subscription uses a SQL filter rule that accepts normal events (no `flowly-target-subscription` property) or requeued dead letters targeted at that subscription. Retry re-publishes to the topic without the target property, so all subscribers receive the retry — handlers should be idempotent when `[RetryPolicy]` is used. Dead letter requeue is targeted: only the originating subscription receives the requeued message.
- **RabbitMQ:** One fanout exchange per event type. One durable per-handler queue bound to the exchange. Retry goes to a per-handler `.retry` queue (isolated — only the failing handler retries).

#### Retry

`[RetryPolicy(maxRetries, delaySeconds)]` is supported on `EventHandlerBase<TEvent>` subclasses, same attribute as for regular handlers.

---

### 5. Recurring Jobs (CRON)

```csharp
[RecurringJob("Nightly Cleanup", "0 2 * * *")]   // 02:00 every night
public class NightlyCleanupJob : RecurringJobHandler
{
    public override async Task Handle(CancellationToken ct) { /* ... */ }
}
```

- CRON expressions: 5-field (standard) or 6-field (with seconds, via Cronos library)
- Register: `.AddRecurringJob<NightlyCleanupJob>()`
- Scheduling: `RecurringJobSchedulerBackgroundService` polls every 5 seconds, calls `IsDue()`, and submits via message queue. One trigger per due run: before sending, `IJobStateRepository.TryRecordTrigger(snapshot, now)` stores the time in `Job.Triggered` with a conditional `ExecuteUpdateAsync` (compare-and-set on the snapshot's `Started`, `Completed` and `Triggered`), and only the host whose update affected a row sends the trigger, so several tracking hosts each running a scheduler do not duplicate it. `RecurringJob.IsTriggerPending(now)` (`Triggered` younger than `RecurringJob.TriggerExpiry`, 5 minutes) keeps a due job from being triggered again; the start update (`UpdateJobStarted`) and re-registration (`CreateRecurringJobState`) clear `Triggered`. A lost trigger is therefore re-sent after at most 5 minutes; a slow one can still run twice. Added by one migration per backend, `RecurringJobTriggered`
- The internal job state handlers (`src/Flowly.Jobs/MessageHandlers/`, except `StartRecurringJobMessageHandler`) carry `[RetryPolicy(JobStateRetryPolicy.MaxRetries, JobStateRetryPolicy.DelaySeconds)]`: 60 retries, 10 seconds apart. A state message handled while the database is unavailable is retried and dead-lettered only when the outage outlasts about 10 minutes; a recurring job whose `Completed` update then is lost stays `Started`, which `IsDue()` treats as running until the handler's service restarts and resets the row. RabbitMQ declares the `.retry` queue for every ordinary queue whatever the retry count, so the internal queues need no change to their declarations.
- The job state handlers `CreateJobStateHandler`, `CreateRecurringJobStateHandler`, `UpdateJobStateHandler`, `UpdateCustomJobStateHandler` and `JobFailedHandler` also carry `[DefaultMessageTimeToLive(JobStateQueueTimeToLive.TimeToLive)]` (14 days, the maximum on the Service Bus Basic tier), so a tracker that is down for more than a day neither misses a job (an expired create message leaves no row for later messages) nor keeps an outdated state. `JobIsAliveMessageHandler` and `StartRecurringJobMessageHandler` keep the 1 day default: an alive signal is stale long before (a running job keeps sending new ones), and a recurring job trigger is only worth keeping briefly, so the default bounds how late one can start a run. RabbitMQ refuses to redeclare an existing queue with a different `x-message-ttl` (`PRECONDITION_FAILED`), so a host with an upgraded tracker fails at startup until the old queues are deleted (README, "Enable job state persistence"); Azure Service Bus keeps the old value on an existing queue; with `createTopology: false` nothing is redeclared and the provisioned value stays; `flowly azure-service-bus emulator-config` and the Aspire `AddFlowly` integration cap it at 1 hour on the emulator (`AddFlowly` only when the Service Bus resource runs as the emulator, applied at `BeforeStartEvent` so the order of `RunAsEmulator` and `AddFlowly` does not matter; a real namespace keeps the configured value). Only the tracker declares these queues: `AddMessageSubmitter` registers no queue.
- Outages: no exception leaves the scheduler's loop. Reading the jobs and submitting each job are caught separately, so one job that cannot be submitted (broker failure, CRON expression that does not parse) does not block the others. Due runs are derived from the job row, so missed ticks of an outage collapse into one run at the first successful read. A failed submission is ambiguous (the trigger may have reached the broker), so the recorded `Triggered` also holds the job for the 5 minute expiry after a failed send or a database outage; there is no in-memory hold. Failures are logged through `RepeatedFailureLog` (error with the exception first, a one-line warning at most every 5 minutes, one line on recovery). `JobMaintenanceBackgroundService` (every minute) catches and logs each of its steps separately the same way
- Execution uses session-based (`ExecutionLane`) processing to prevent parallel runs
- Recurring jobs do NOT support retry or dead letter tracking — the scheduler re-triggers on the next CRON tick
- Failure detection settings: `[RecurringJob(..., MaxRunMinutes = n, StartGraceMinutes = n)]` (`0` = default, negative throws) or `RecurringJobHandlerOptions.MaxRunDuration` / `StartGracePeriod` (must be positive) in `Configure`, which wins over the attribute; `RecurringJobHandlerOptionsResolver` validates them at registration. Defaults: `RecurringJob.DefaultMaxRunDuration` (30 minutes) and `DefaultStartGracePeriod` (15 minutes). `RecurringJobHandlerBackgroundService` sends them in `FlowlysysCreateRecurringJobStateMessage` as `MaxRunDurationSeconds` / `StartGracePeriodSeconds` (rounded up to whole seconds; null = default) together with `Enabled`, and the tracker stores them on the `Job` row on every start of the handler's service. Older senders send none of them: the row keeps the defaults and stays enabled.
- `RecurringJobHandlerOptions.Enabled = false`: the handler service records the job (so the dashboard shows it as disabled) but creates no execution lane processor; `RecurringJobSchedulerBackgroundService` and both maintenance steps below skip rows with `Enabled == false`. The dashboard disables *Run now* for it.
- Overrun: `JobStateRepository.FailOverranRecurringJobs` (maintenance, every minute) fails an enabled recurring job that is `Started` for longer than its max run duration: state `Failed`, `Completed` = now, `FaultReason = RecurringRunOverranFaultReason`, conditional on the `Started` it read, and raises failure kind `hung` (recurring). `Completed` makes `IsDue` true again, so the next CRON tick triggers a run, which waits on the execution lane for the overrunning one. A later `Completed` of that run overwrites the failure (timestamp ordering below) and raises `HungJobRecovered`.
- Missed run: `TryRecordTrigger` sets `Job.FirstTriggered ??= triggered`, so re-sent triggers of the same run (after `TriggerExpiry`) keep the first time; `UpdateJobStarted` clears `Triggered` and `FirstTriggered`. `FailMissedRecurringJobs` fails an enabled job whose `FirstTriggered` is older than its start grace period (state `Failed`, `FaultReason = RecurringRunMissedFaultReason`, `Triggered` and `FirstTriggered` cleared, conditional on the `FirstTriggered` it read) and raises failure kind `missed` (recurring); clearing the trigger lets the scheduler send the next one. A `Started` clears both fault reasons.
- `IJobTrackingService.RemoveRecurringJob(jobId)` / `IJobStateRepository.RemoveRecurringJob` deletes a recurring job row with its custom state and alive status rows in one transaction (false when there is no recurring job with that id); the dashboard exposes it as `DELETE {pathPrefix}/api/recurring-jobs/{jobId}` behind the submit (mutation) policy, gated by `FlowlyDashboardOptions.AllowRemovalOfScheduledJobs` (default `false`; returns `403` and hides the remove button in the UI when disabled; surfaced as `allowRemovalOfScheduledJobs` in `GET /api/config`). A service that still registers the handler recreates the row at startup.
- Migration `RecurringJobFailureDetection` (SQL Server, PostgreSQL, SQLite) adds `FirstTriggered`, `MaxRunDurationSeconds`, `StartGracePeriodSeconds` (nullable) and `Enabled` (default true) to `Jobs`.

---

### 6. Retry Policy

Apply `[RetryPolicy(maxRetries, delaySeconds)]` to any `MessageHandler<T>`, `JobHandler<T>`, or `BatchMessageHandler<T>`. Alternatively, set via `Configure(HandlerQueueOptions options)`.

**How it works:**
- On exception: if `RetryCount < MaxRetries`, Flowly re-publishes the message to the same queue with `RetryCount + 1` in the `flowly-retry-count` application property and a `ScheduledEnqueueTime` of `now + delaySeconds`
- The original message is explicitly completed (ACKed)
- On final failure (retries exhausted): normal handlers dead-letter the message; job handlers send `JobFailed` and complete the message

**Job retry state:** The `Job` DB row stays in `Started` during retries. The `RetryAttempt` column is updated on each attempt. On exhaustion, the job transitions to `Failed`. While a job waits for its retry it is reported alive until the scheduled time (see "Hung job detection").

**Retry hook:** after republishing and completing, `MessageProcessingBackgroundService` calls `IMessageHandlingStrategy<T>.OnRetryScheduled(receivedMessage, scheduledTime, ...)`, a default interface method that does nothing unless the strategy implements it (only `JobMessageHandlingStrategy` does). It is not called on success, rejection or exhausted retries. It is called after the original message was completed (with `ReadAndDelete` there is nothing to complete), so a slow call does not widen the window in which the original is delivered again next to its retry. An exception from it, including a cancellation, is logged and ignored, because the delivery has already been handled.

Retry logic lives in the Flowly core layer (`MessageProcessingBackgroundService`) and is transport-agnostic. The transport is responsible for honoring `ScheduledEnqueueTime` on send (ASB: `ServiceBusMessage.ScheduledEnqueueTime`).

### Handler Steps and Send Steps

Cross-cutting behavior around handlers (**handler steps**) and before sends (**send steps**), selected by message type. All types are in the `Flowly` namespace of the core package, so every transport gets them. User-facing guide: the "Handler steps and send steps" section of `README.md`.

**Registration** (on `IFlowlyBuilder`, once per `Configuration`):

| Method | Step base class | Lifetime |
|---|---|---|
| `AddHandlerStep<T>()` | `HandlerStep<TMessageFilter>` or non-generic `HandlerStep` (`HandlerStep<object>`) | Scoped, plus a singleton `HandlerStepRegistration(stepType, filterType)` |
| `AddSendStep<T>()` | `SendStep<TMessageFilter>` or non-generic `SendStep` | Scoped, plus a singleton `SendStepRegistration(stepType, filterType)` |

The filter type is read from the step's `HandlerStep<>` / `SendStep<>` base type at registration (`StepFilterTypeResolver`); a type not deriving from the base class throws `ArgumentException`. A step runs when the runtime type of the message is assignable to the filter (interface, base class or `object`). `HandlerStepRunner` and `SendStepRunner` cache the ordered matching step types per runtime message type; with no match the call site is a direct call. Registration order is execution order, the first registered step is the outermost, and a step applies to every handler (or sender) of the same `Configuration` whose message type matches, whether it is registered before or after the handler.

**Handler step API.** `HandlerStep<T>.Handle(HandlerStepContext<T> context, HandlerStepDelegate next)` is the primitive; the default awaits `OnBeforeHandlerExecution`, `next()`, `OnAfterHandlerExecution` (both virtual, protected). `HandlerStepContext<T>` has `Message`, `Properties` (`MessageProperties`), `HandlerType` (concrete handler class) and `CancellationToken`, and a public constructor for unit tests. `HandlerStepDelegate` takes no arguments, so a step cannot replace the message or the token; the context has no response. The base class implements the internal `IHandlerStepInvoker`, which casts `object` to the filter type.

**Handler step execution semantics:**
- *Wrapped region:* exactly the user's `Handle` call. Corrupt-body dead lettering, retry republishing, completion, dead lettering, job state messages and call replies stay outside the steps. Steps run inside the existing handling `Activity`; no per-step span or metric.
- *Exceptions:* from a step or the handler they unwind through the enclosing steps and then take the existing retry / dead letter / job-failed logic unchanged.
- *Short-circuit:* returning without calling `next` skips the handler and the inner steps and the delivery completes as a success. A step that swallows an exception also makes the delivery succeed. There is no abort flag.
- *`OnAfterHandlerExecution`* runs only when the inner steps and the handler completed without an exception.
- *Retries:* steps run on every attempt (a retry is a new delivery); `Properties.RetryCount` identifies the attempt.
- *Scope:* steps are resolved from the same per-message DI scope as the handler (`serviceProvider` / `scope.ServiceProvider` at the call site), so they share scoped services such as a `DbContext`.
- *Ordering:* registration order, first registered outermost; the runner folds the chain from the innermost step outwards around the handler call.
- *Cancellation:* the token is the delivery's processing token, cancelled on shutdown.

**`IHandlerStepRunner.Run` call sites** (each wraps only the user's `Handle`):

| Handler kind | Call site |
|---|---|
| `MessageHandler<T>` | `StandardMessageHandlingStrategy.HandleMessage` |
| `CallHandler<T, TReturn>` | `CallMessageHandlingStrategy.HandleMessage`, around `handler.InvokeHandle`; the request side only. The reply is sent after the steps. When a step did not call `next`, no return message exists, a warning is logged, the delivery completes and the caller times out. A failed or dead-lettered call produces no reply either. If sending the reply fails the delivery is retried and the steps run again |
| `JobHandler<T>` | `JobMessageHandlingStrategy.HandleMessage` in `Flowly.Jobs`, between the `Started` and `Completed` job state messages, with the alive signal running. A step exception is wrapped in `JobException` like a handler exception and fails the job attempt; a step that skips `next` completes the job without running the handler |
| `EventHandlerBase<TEvent>` | `EventHandlerBackgroundService.OnProcessMessage`, inline (no strategy); each subscriber has its own delivery, scope, retry and dead letter path |
| `BatchMessageHandler<T>`, `MessageStreamHandler<T>`, `RecurringJobHandler` | Not routed through the runner |

**Startup diagnostics.** `HandlerStepConfigurationValidator` (hosted service, so registration order does not matter) logs a warning for a step type registered more than once and for a step whose filter matches the message type of no registered message, event, call or job handler (`RegisteredHandlerMessageTypes`). There is no equivalent validator for send steps.

**Non-retryable failures.** `MessageRejectedException(reason)` (also `(reason, innerException)`; `Reason` equals `Message`), or any exception assignable to a type registered with `FlowlyOptions.NonRetryable<TException>()` (subclasses included, repeated registration ignored), skips `[RetryPolicy]`. `NonRetryableExceptionClassifier` (singleton built from `FlowlyOptions`) unwraps `IHandlerExceptionWrapper` (implemented by the Jobs `JobException`) and decides. `MessageProcessingBackgroundService` (message, call and job handlers) and `EventHandlerBackgroundService` consult it before republishing; a non-retryable failure calls `OnRetriesExhausted` immediately (dead letter with `exception.Message` as reason, or `FlowlysysJobFailedMessage` for a job) and records a failed metric. It has no effect on batch, stream and recurring handlers. A rejected call is dead-lettered and the caller times out.

**Send step API.** `SendStep<T>.Handle(SendStepContext<T> context, SendStepDelegate next)` with default `next()`. `SendStepContext<T>` has `Message` and `CancellationToken` and a public constructor. `next()` performs the actual send. The base class implements the internal `ISendStepInvoker`.

**Send step execution semantics:**
- *Wrapped region:* the submitter's whole submit logic, so steps run outside the send span and metrics. A step that throws is not counted as a failed send, and a step's own `Activity` becomes the parent of the `flowly.send` span.
- *Exceptions:* propagate to the caller unchanged; nothing is published; no retry.
- *Short-circuit:* not calling `next` silently drops a `Send`, `Record` or `RaiseEvent`. `CallSubmitter` and `JobSubmitter` capture the result inside `next`; when it never ran they throw `InvalidOperationException` ("A send step prevented ...").
- *Scope:* the senders are singletons holding the root provider, so `SendStepRunner` creates a fresh `AsyncScope` per send and only when at least one step matches. Scoped state the caller populated (for example a request-middleware-populated current user holder) is not visible; identity must come from a source not bound to the DI scope (`IHttpContextAccessor`). A send step cannot join the caller's transaction or `DbContext`.
- *Async-local state:* `Activity.Current` and `HttpContext` (through `IHttpContextAccessor`, within the request's async flow) flow through the fresh scope.

**`ISendStepRunner.Run` call sites:**

| Sender | Call site |
|---|---|
| `IMessageSender.Send`, `IMessageRecorder.Record` | `MessageSubmitter` (same submitter; streams are flagged) |
| `IEventSender.RaiseEvent` | `EventSubmitter` |
| `IMessageCaller.Call` | `CallSubmitter`; steps run before the pending call is registered and before the timeout starts, so a throwing step rejects the call immediately |
| `IJobMessageSender.QueueJob` | `JobSubmitter` in `Flowly.Jobs`; steps run before the create-job-state message, so a rejected job leaves no job record |

**System-message exclusion.** Flowly's internal messages implement the internal marker `IFlowlySystemMessage` (all `Flowlysys*` messages in `Flowly.Jobs`, enforced by `FlowlysysMessageConventionTests`), and `SendStepRunner` sends them directly without steps. The Dashboard uses the same marker to never offer or accept them on its submit page. Retry republishing, call replies, dead letter requeue and the recurring-job scheduler use the transport clients directly and never reach the submitters.

**Trade-offs to keep in mind.** The `next` delegates are parameterless on purpose, so there is no per-message timeout step. Identity does not travel in `MessageProperties` (no header bag), so a receiver-side authorization step has to rely on a field in the message and cannot defend against manual publishing. Design record: `docs/proposals/handler-pipeline-assessment.md`.

### OpenTelemetry registration (`Flowly.OpenTelemetry`)

- `builder.AddFlowlyOpenTelemetry()` — registers Flowly's meter and activity source on the host's OpenTelemetry pipeline (`.WithMetrics(m => m.AddFlowlyInstrumentation()).WithTracing(t => t.AddFlowlyInstrumentation())`) and sets `IncludeFormattedMessage`/`IncludeScopes` on the OTel logger options. Exporters are added with a second, additive `builder.Services.AddOpenTelemetry()` call.
- `builder.AddFlowlyOpenTelemetry(serviceName)` — the same, plus a default `service.name` resource attribute. Precedence: `OTEL_SERVICE_NAME` (blank counts as unset), then `service.name` in `OTEL_RESOURCE_ATTRIBUTES`, then `serviceName`; both are read from `IConfiguration` when the providers are built (`ServiceNameResourceDetector`, added after the SDK's own environment detectors). Throws `ArgumentException` for a null, empty or whitespace name. The `flowlyapp` and `flowly` templates use this overload.
- `.AddFlowlyInstrumentation()` on a `MeterProviderBuilder` / `TracerProviderBuilder` — composes Flowly into an existing pipeline, such as Aspire's `ServiceDefaults`.

Flowly emits nothing unless `FlowlyOptions.EnableTelemetry` is `true`.

### Custom OpenTelemetry Tags on Message Spans

Implement `IOpenTelemetryTagsProvider` on a message contract to attach business-level tags to the Flowly OTel spans for that message. Flowly calls `GetOpenTelemetryTags()` and sets each key-value pair on the active `Activity` — both on the producer (`flowly.send` / `flowly.event.raise` / `flowly.call`) and consumer (`flowly.handle` / `flowly.event.handle`) span.

```csharp
public record SubmitOrderMessage(string OrderId, string CustomerId) : IOpenTelemetryTagsProvider
{
    public IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags() =>
    [
        new("order.id", OrderId),
        new("customer.id", CustomerId),
    ];
}
```

Tags appear in Jaeger (and any OTel backend) and can be used as search filters. High-cardinality values like IDs are suitable for trace tags but **not** for metrics labels (would explode cardinality).

This is opt-in and transport-agnostic. Applied on the sending side by every sender (`IMessageSender`, `IMessageRecorder`, `IEventSender`, `IMessageCaller` and `IJobMessageSender.QueueJob`) and on the receiving side for `MessageHandler<T>`, `JobHandler<T>`, `CallHandler<T, TReturn>` (the response message's tags go on the `flowly.call.reply` span) and `EventHandlerBase<TEvent>`. Not applied on the receiving side to `BatchMessageHandler<T>` and `MessageStreamHandler<T>` (ambiguous cardinality across a batch); `RecurringJobHandler` has no message contract.

`JobSubmitter` uses the same `ISubmitterInstrumentation` as `MessageSubmitter`: the `flowly.send {queueName}` span (message id = `JobId`) is started, and the custom tags are evaluated, before anything is sent. When the span is started, a `GetOpenTelemetryTags()` that throws therefore fails `QueueJob` with that exception, marks the span as failed and leaves no job record; when no span is started (no listener, or the sampler drops it), the tag code does not run. The internal `FlowlysysCreateJobStateMessage` is sent inside the span through `IMessageSender`, so its own `flowly.send` span is a child of the job's span and the job is one trace, also without a caller activity or with an unrecorded one; it never carries the job's custom tags. It also follows the job span's sampling decision: when the sampler does not record the job's span, the OpenTelemetry SDK still creates it unrecorded (it has no local parent), and `FlowlyInstrumentationConstants.ResolveProducerParentContext` keeps the current context as the parent when the current activity or any of its local ancestors comes from Flowly's activity source (compared by name), so the create-job-state send is not recorded either; the SDK usually creates no activity at all for a child of a local unrecorded parent, and the job's trace context still propagates with the message. Only an unrecorded activity with no Flowly ancestor, such as an ASP.NET Core request without its instrumentation, gets a fresh recorded trace in which the Flowly span is the root span with no parent span id (`FlowlyInstrumentationConstants.StartProducerActivity` clears `Activity.Current` while the span starts, because the runtime would otherwise make the caller's activity, from the other trace, its parent). The same applies to messages sent inside an unrecorded `flowly.handle` span, including from an unrecorded activity the handler starts itself. A failure to send the create-job-state message marks the job's span as failed and counts in `flowly.message.submitter.failed` for the job queue. `flowly.message.submitter.duration` measures only the send of the job message. The transports stamp `Activity.Current` on the job message, so on the first delivery the job handler's `flowly.handle` span is a child of that span; on RabbitMQ and Azure Service Bus a retry's span is a child of the previous attempt's `flowly.handle` span, because the republish happens inside it.

**Outcome on spans.** The code that starts a Flowly span also sets its `outcome` tag (`success`, `failed`, `retry`, `halted`), the error status and the `flowly.stream.halted` event, with the `ActivityOutcomeExtensions` on the `Activity?` that the instrumentation's `Start...` method returned; the `Record...` methods only record metrics. This covers every span Flowly starts, including the failure paths of dead letter requeue and discard (`failed` with the error status, also when claiming the record throws), a retry republish that throws (the `flowly.handle` and `flowly.event.handle` span is `failed` and the exception propagates as before), a `GetOpenTelemetryTags()` that throws, a failed recurring job (the `flowly.handle` span is `failed` when the `RecurringJobHandler` throws, before the exception is rethrown as `JobException`, whose later error callback only counts the failure and fails the job, and also when sending the `Started` or `Completed` job state fails), and the `flowly.call.response` span on the caller's reply queue (`success` when the response completes a pending call, `failed` when it cannot be read; a readable late response whose caller has already timed out gets no outcome and keeps the status unset, but gets the span event `flowly.call.response.late`). A throwing `GetOpenTelemetryTags()` marks the span `failed`: on the sending side (`Send`, `Record`, `RaiseEvent`, `Call`, `QueueJob` and the call reply) the tags are applied inside the send's `try`, so nothing is sent, the `*.failed` send metric is counted and the exception reaches the caller (`Call` applies them before the pending call is registered, so no pending entry is left behind); on the receiving side (`MessageHandler<T>`, `JobHandler<T>`, `CallHandler<T, TReturn>`, `EventHandlerBase<TEvent>`) the message behaviour is unchanged: the exception escapes before the handler runs, Flowly neither completes nor dead-letters the message and counts no handler outcome metric, and the transport's own error handling decides what happens to the delivery; only the span is marked `failed`. For `ISubmitterInstrumentation`, which is public and replaceable, the senders write the outcome onto whatever activity a custom `StartSending` returns. Never write to `Activity.Current` for this: when the span was not started (no listener, or dropped by the sampler) it is the caller's activity or an enclosing Flowly span, and a handler can leave its own activity current.

---

### 7. Job State Tracking

Job state tracking requires a database backend. Register it using the provider-specific extension method:

```csharp
// SQL Server (backend processor that runs jobs)
builder.AddSqlServerJobStateTracking("JobsDb");

// PostgreSQL (backend processor that runs jobs)
builder.AddPostgresJobStateTracking("JobsDb");

// SQLite — file-based or in-memory; suited for development, testing, and lightweight deployments
builder.AddSQLiteJobStateTracking("Data Source=jobs.db");
```

The `connection` parameter accepts either a connection string name from `IConfiguration` (resolved under `ConnectionStrings:`) or a literal connection string — the same convention used by transport providers such as `UseAzureServiceBus`.

The SQLite registrations (`AddSQLiteJobStateTracking`, `AddSQLiteDeadLetterTracking`, `AddSQLiteMessageStreamPersistence` and the SQLite `AddJobStateTrackingClient`/`AddDeadLetterTrackingClient`) parse the connection string at registration to detect in-memory databases. When the name is not configured under `ConnectionStrings:` and is not a SQLite connection string itself, registration still completes, like the SQL Server and PostgreSQL variants, so `flowly` queue discovery lists the job queues of a host run without its connection strings; the first database access (the startup migration, or the first query when migrations are off) throws `InvalidOperationException` (`Connection string '<name>' is not configured. ...`) from an EF Core connection interceptor. A configured value that is not a valid SQLite connection string still fails at registration.

All three accept an optional `enableMigrations` parameter (default `true`) that runs EF Core migrations at startup, and an optional `Action<JobStateTrackingOptions>` for cleanup configuration:

```csharp
builder.AddSqlServerJobStateTracking("JobsDb", configure: options =>
{
    options.DeleteCompletedJobsAfter = TimeSpan.FromDays(30);
    options.DeleteFailedJobsAfter = TimeSpan.FromDays(7);
});
```

When `DeleteCompletedJobsAfter` or `DeleteFailedJobsAfter` is set, the job maintenance background service deletes jobs based on their `Completed` timestamp, together with their `CustomJobStates` and `JobAliveStatuses` rows (those tables have no foreign key to `Jobs`). It deletes up to 1000 jobs per transaction, so a large backlog is removed in several transactions within one pass. If not set, jobs are kept indefinitely. The `RemoveOrphanedJobRows` migration of each backend deletes the custom state and alive status rows that earlier versions left behind for jobs that no longer exist (including a custom state row per recurring job and host start). Because it deletes every such row, rows of a job whose create message an older instance is processing during a rolling upgrade can be deleted too; the next alive signal recreates the alive status. An alive signal that arrives after retention has deleted its job (a job failed as hung that keeps running, or a backlog of alive messages) inserts a new alive status row with no job behind it; job maintenance removes such rows (see "Maintenance" below), whether or not retention is configured.

**For read-only API services** that need to query job state but do not process jobs, use the lightweight client:

```csharp
builder.AddJobStateTrackingClient("JobsDb");  // SQL Server
builder.AddJobStateTrackingClient("JobsDb");  // PostgreSQL (same method name, different package)
builder.AddJobStateTrackingClient("Data Source=jobs.db");  // SQLite (same method name, different package)
```

This registers only `IJobTrackingService` without the job processing infrastructure.

**Querying job state — use `IJobTrackingService`:**

```csharp
// Inject IJobTrackingService — never use IDbContextFactory<JobStateDataContext> directly
var jobs = await jobTrackingService.GetJobs(ct);             // all non-recurring jobs
var recurring = await jobTrackingService.GetRecurringJobs(ct); // recurring jobs with LastCompleted
var page = await jobTrackingService.QueryJobs(JobQuery.ForUser(userId) with { CorrelationId = batchId, Take = 20 }, ct);
var groups = await jobTrackingService.QueryJobGroups(JobQuery.ForUser(userId), ct);
var details = await jobTrackingService.GetJob(jobId.InnerId, JobQuery.ForUser(userId), ct);
var submitters = await jobTrackingService.QuerySubmitters(new JobSubmitterQuery { Prefix = "a" }, ct); // admins only
```

`GetJobs()` returns `IReadOnlyCollection<JobInfo>`. `GetRecurringJobs()` returns `IReadOnlyCollection<RecurringJobInfo>`, which includes `LastCompleted` showing the most recent successful execution timestamp. `JobInfo` has `SubmittedBy` and `CorrelationId` init properties.

**Job queries** (`QueryJobs`, `QueryJobGroups`, `QuerySubmitters`, `GetJob`; one-time jobs only):

- `JobQuery` (public sealed record, `Flowly.Jobs`) has a private constructor and a private-init `SubmittedBy`; it is created only with `JobQuery.ForUser(userId)` (`ArgumentException.ThrowIfNullOrWhiteSpace`) or `JobQuery.All()`, and refined with `with`: `CorrelationId`, `WithoutCorrelationId` (the two throw `ArgumentException` when combined; `QueryJobGroups` rejects `WithoutCorrelationId`), `JobTypeName`, `States` (null or empty = no filter), `Skip`, `Take` (`DefaultTake` = 100), `IncludeTotalCount`. `JobSubmitterQuery` has `Prefix`, `Skip`, `Take`, `IncludeTotalCount`. Results: `JobPage`, `JobGroupPage`, `JobSubmitterPage` (`Items`, `TotalCount` null unless requested), `JobGroupInfo(CorrelationId, JobTypeName, FirstCreated, CreatedCount, StartedCount, CompletedCount, FailedCount)` with `TotalCount`, `JobDetails(JobInfo Job, string? CustomState)`.
- Order: jobs newest first by `Created`, then `JobIdentifier`; groups newest first by `FirstCreated` (MIN `Created`), then correlation id and job type; submitters by value. The user, correlation id and job type filters restrict the job rows before grouping (so a group of `ForUser` counts only that user's jobs and another user's correlation id or job id reveals nothing); for groups `States` is applied as `HAVING COUNT(CASE state IN (...)) > 0` (`HasJobInOneOf` uses `g.Count(...) > 0` on purpose, despite the Any-over-Count rule: it gives a plain HAVING, `g.Any(...)` a correlated subquery), so the counts cover the whole group. Jobs without a correlation id are not grouped.
- Implementation: `JobQueryReader` (internal, singleton, `IJobQueryReader`, registered in `AddRepositories`, so `AddJobStateTrackingClient` has it) runs plain LINQ with `AsNoTracking`; page and total count run in parallel on separate contexts like `DeadLetterRepository.Query`. The new interface members have default implementations (`JobQueryEvaluator`, in memory over `GetJobs`, ordinal comparison; `GetJob` returns no custom state), so external `IJobTrackingService` implementations keep compiling.
- Flowly filters, it does not authorize: the host takes the user id from the signed-in user; `JobQuery.All()` and `QuerySubmitters` (every submitter) are for administrators. Rows appear asynchronously after `QueueJob`, `Started` includes waiting for a retry, and a short `DeleteCompletedJobsAfter` shrinks a running group's total. Comparisons follow the database: SQL Server's default collation ignores case and trailing spaces (filters, grouping, distinct submitters), SQLite's `LIKE` prefix ignores ASCII case, PostgreSQL is exact; the default implementation is ordinal. `JobInfo.SubmittedBy` and `CorrelationId` also appear in the Dashboard's `/api/jobs` JSON.
- Dashboard: `GET api/jobs` and `GET api/job-groups` take the optional `submittedBy`, `correlationId`, `jobTypeName`, repeatable `state` (case-insensitive names), `skip` and `take` (1 to 1000) query parameters, plus `withoutCorrelationId` on `api/jobs` (rejected with `400` on `api/job-groups` and together with `correlationId`), parsed by the internal `JobQueryParameters` into `JobQuery.ForUser(submittedBy)` or `JobQuery.All()` and passed to `QueryJobs` / `QueryJobGroups`; with `take` the number of matches is returned in `X-Total-Count`. Without `take` a page of `JobQuery.DefaultTake` (100) is returned, no longer every job. `GET api/job-submitters?prefix=&take=` (1 to 100) calls `QuerySubmitters` for the submitter filter's suggestions. All three are viewer endpoints: everyone allowed into the Dashboard sees every job and submitter; per-user views belong in the host. The SPA's jobs page pages and filters in the database (text filters debounced) and has a Groups view with progress per (`CorrelationId`, `JobTypeName`). A job queued from the submit page goes through `QueueJob(message, ct)`, so the registered `IJobSubmitterIdentityProvider` supplies `SubmittedBy` (none without a provider); the Dashboard deliberately does not use its dead letter `ResolveRequester` (name first, cut to 200 characters), which would not match the value the application stores. `SubmitterDispatcher` binds `QueueJob` through a delegate closed over placeholder types (`CloseOver`), never a lookup by method name, because `QueueJob` is overloaded.

**Database entities (EF Core — internal, do not access directly):**

| Table | Purpose |
|---|---|
| `Job` | Core job record (state, timestamps, fault reason, retry attempt, attempt whose end was reported, CRON info) |
| `JobAliveStatus` | Last alive timestamp of a job, used for hung job detection |
| `CustomJobState` | Arbitrary JSON progress data |
| `JobType` | Lookup table for job type names |

**Job lifecycle states:** `Created → Started → Completed / Failed`

The state messages of one job travel on different internal queues (`Started` and `Completed` on one, `Failed` on another), and several tracking instances compete for each queue, so they can be applied in any order. A job that fails or completes within milliseconds regularly has its end applied before its start. The tracker therefore orders them by attempt number, not by arrival or timestamp:

- `RetryAttempt` is the attempt of the most recently recorded start (`flowly-retry-count` of the delivery, `0` for the first run).
- `EndedAttempt` (nullable column) is the attempt whose end was last reported. `JobMessageHandlingStrategy` sends the attempt with `Completed` (`FlowlysysUpdateJobStateMessage.EndedAttempt`) and with the failure (`FlowlysysJobFailedMessage.EndedAttempt`). Both fields are optional on the wire: a job service of an older version does not send them, and an older tracker ignores them. `FlowlysysUpdateJobStateMessage.RetryAttempt` is not used for this, because older job services send it as `0` with `Completed`.
- Failures inferred by the tracker (`Hung job`) do not set `EndedAttempt`, so a later `Started` of the same attempt still overwrites them. A failure is inferred when `CurrentState == Failed` and `EndedAttempt` is null or lower than `RetryAttempt`; otherwise it was reported for the recorded attempt. A failure reported by an older job service also has no `EndedAttempt`; its reason tells it apart (anything but `JobStateRepository.HungJobFaultReason`).

Rules for a message of attempt `a` (each is one conditional `ExecuteUpdateAsync`; the conditions are evaluated by the database, so hung job detection or another tracking instance cannot commit between a read and a write):

| Message | Applied when | Effect |
|---|---|---|
| `Started` of attempt `a` | recurring job, or `a >= RetryAttempt` and (`EndedAttempt` is null or `a > EndedAttempt`) | state `Started`, `Started` = its time, `Completed` cleared, `RetryAttempt = a`; `FaultReason` cleared when it is `Hung job`, a start deadline reason (`StartDeadlineMissedFaultReason`, or one starting with `JobMessageNotSentFaultReason`) or when `EndedAttempt` is set (an end of an earlier attempt was reported), otherwise kept |
| `Started` of attempt `a`, otherwise | `Started` is null or `a > RetryAttempt` | only `Started` and `RetryAttempt` are filled in, so the start time of an attempt whose end arrived first is not lost; state, `Completed` and `FaultReason` are kept |
| `Completed` of attempt `a` | `a >= RetryAttempt` and (`EndedAttempt` is null or `a >= EndedAttempt`) | state `Completed`, `Completed` = its time, `FaultReason` cleared, `EndedAttempt = a` |
| Failure of attempt `a` | as `Completed`, except when `EndedAttempt == a` and the job is `Completed` | state `Failed`, `Completed` = its time, `FaultReason` = reason (cut to 1024 characters, the column size), `EndedAttempt = a` |
| `Completed` or failure without attempt (older job service, recurring job) | always | as above, `EndedAttempt` unchanged |
| Hung job detection | state `Started`, no sign of life for 30 minutes | state `Failed`, `FaultReason = Hung job`, `EndedAttempt` unchanged |
| Recurring overrun (maintenance) | recurring, enabled, `Started` and running longer than `MaxRunDurationSeconds` (default 30 minutes) | state `Failed`, `Completed` = now, `FaultReason = RecurringRunOverranFaultReason` |
| Recurring missed run (maintenance) | recurring, enabled, `FirstTriggered` older than `StartGracePeriodSeconds` (default 15 minutes) | state `Failed`, `Completed` = now, `FaultReason = RecurringRunMissedFaultReason`, `Triggered` and `FirstTriggered` cleared |
| Missed start deadline (maintenance), or failure with `OnlyIfCreated` (receiver past the deadline, `QueueJob` that could not send the job message) | non-recurring, state `Created` (maintenance: `StartBefore` more than 5 minutes ago) | state `Failed`, `Completed` = now or its time, `FaultReason` = `JobStateRepository.StartDeadlineMissedFaultReason` or the reported reason, `EndedAttempt` unchanged |
| Alive signal stamped `t` | non-recurring, `Failed` with `FaultReason = Hung job`, `EndedAttempt` null or lower than `RetryAttempt`, `Completed < t`, and `t` moved `LastAliveTimestamp` forward | state `Started`, `Completed` and `FaultReason` cleared |

Consequences:

- The final state does not depend on the order in which the messages of a job are processed: an end overtaking its start, a `Completed` and a `Started` of one attempt swapped by two tracking instances, retries whose messages arrive interleaved.
- An end of an earlier attempt than the recorded start is ignored: that attempt was delivered twice (the broker redelivered it after its retry was already published), and the later attempt reports its own end.
- A `Started` of an attempt whose end was reported does not change the state; it is a late or redelivered start of that attempt. A redelivered attempt that runs again shows the reported end while it runs.
- When both ends of the same attempt are reported (a redelivery after the first run's acknowledgement was lost), `Completed` wins over the failure, whatever the order: the work was done.
- A `Started` of the same attempt without a reported end applies again (redelivery after a crash, after an inferred failure).
- A reason reported by an older job service (no attempt) is kept on a job that starts again only while `EndedAttempt` is null. During a rolling upgrade, an old-version failure that arrives after a new-version end of the same job has `EndedAttempt` already set, so a later `Started` clears its reason.
- State messages queued before the upgrade carry no attempt, and rows created before it have `EndedAttempt` null, so they are applied in arrival order as before; only jobs handled by new job services and recorded by new trackers are ordered by attempt.
- Recurring jobs send no attempt, so they are ordered by timestamp instead: a `Started` applies when `Completed` is null or not later than it, and a `Completed` or failure applies when `Started` is null or not later than it. A retried `Started` of a finished run therefore leaves the job `Completed` (the scheduler would otherwise treat it as running, `RecurringJob.IsDue` treats `Started` without `Completed` as running), and a retried `Completed` of an earlier run does not end the next run. A `Started` that is skipped this way still records its time when none was recorded.

**Missing job row:** a state message (`Started`, `Completed`, failure) whose job row does not exist yet (the create message travels on its own queue and may be processed later) fails at once with `InvalidOperationException`, without waiting inside the handler, and the retry policy of the handler tries again 10 seconds later, up to 60 times. Waiting inside the handler is avoided because the state handlers process one message at a time, so a message whose row never appears would hold up the whole queue and shutdown while it waits. A message is dead-lettered when the row is still missing after the retries: the row was deleted by retention or the create message was lost. The create handlers are idempotent (a retry after a partly applied create keeps the existing job and custom state rows), because a retried create can find rows from the first attempt. The recurring job create handler, sent each time a host registering the recurring job starts, resets the existing row and creates the custom state row (when missing) for the id of the stored job row, so it never leaves a custom state row of an id that was not stored.

| Recorded state | `Started` | `Completed` | `FaultReason` | `RetryAttempt` | `EndedAttempt` |
|---|---|---|---|---|---|
| `Created` | null | null | null | `0` | null |
| `Started` | time of the latest recorded attempt | null | null, or the reason of a failure reported without attempt | attempt of the latest start | attempt of an earlier reported end, or null |
| `Completed` | time of the latest recorded attempt | time of completion | null | attempt of the latest start | attempt that completed (null from older job services) |
| `Failed` | time of the latest recorded attempt (null when no start arrived) | time of failure | reason | attempt of the latest start | attempt that failed (null when inferred or from older job services) |

**Maintenance:** `JobMaintenanceBackgroundService`, a hosted service registered by job state tracking (not a recurring job, no queue of its own), runs every minute and
- fails hung jobs (see below),
- fails jobs that missed their start deadline (see "Job start deadline"),
- fails recurring runs that overran their max run duration or did not start within their start grace period (see "5. Recurring Jobs"),
- deletes completed and failed jobs per `JobStateTrackingOptions` (based on `Completed` timestamp), together with their custom state and alive status rows,
- deletes alive status rows whose job row does not exist and whose `LastAliveTimestamp` is more than 30 minutes old (`HungJobThreshold`), in one `ExecuteDeleteAsync` (`JobStateRepository.RemoveOrphanedJobAliveStatusesOlderThan`). Alive signals of a job that retention or an expired create message left without a job row would otherwise accumulate. The insert of an alive signal cannot require the job row, because a signal can arrive before the create message (see *Ordering* below); deleting only rows past the hung job threshold changes nothing for such a job, because hung job detection ignores an alive timestamp that old anyway, and a later signal inserts the row again.

**Job start deadline:** a job that never starts (its job message expired on the broker, could not be sent, or cannot be read) must not stay `Created` forever, so every job gets a start deadline.

- `[JobStartTimeout("d.hh:mm:ss")]` (`Flowly.Jobs.JobStartTimeoutAttribute`) on the job contract sets the limit; contracts without it get `JobStartTimeoutAttribute.DefaultStartTimeout` (1 day, the default queue time to live). The value must be greater than zero and at most `MaxStartTimeout` (3650 days); it cannot be turned off. An invalid value throws `ArgumentException` from `AddJobSubmitter` / `AddJobHandler`.
- *Sender:* `JobSubmitter` computes `StartBefore` (UTC now plus the limit), stores it on `FlowlysysCreateJobStateMessage.StartBefore` (optional on the wire; an older sender sends none) and on the job message as `MessageProperties.StartBefore`, which every queue transport carries in the reserved `flowly-start-before` property (`FlowlyMessageProperties.StartBefore`, Unix milliseconds) and retries keep. When sending the job message throws, it tries once to send `FlowlysysJobFailedMessage` with `OnlyIfCreated` and the reason `JobMessageNotSentFaultReason: <exception message>`, bounded by a 10 second timeout, logs a failure of that send as a warning, and rethrows the original exception. An older tracker drops the unknown `OnlyIfCreated` field and applies such a failure in any state, so tracking services are upgraded before the services that queue jobs.
- *Job row:* `Job.StartBefore` (nullable, stored in UTC: PostgreSQL rejects other offsets and the SQLite converter orders non-UTC offsets wrongly). Rows recorded before the upgrade, and jobs queued by older senders, have none and are never failed by the deadline.
- *Receiver:* `JobMessageHandlingStrategy.HandleMessage` checks the deadline before sending `Started`. Past it, when `RetryCount == 0`, `MessageProperties.Redelivered` is false and `DeliveryCount` is null or at most 1, it does not run the handler or the handler steps, logs a warning, sends `FlowlysysJobFailedMessage` with `OnlyIfCreated` and `StartDeadlineMissedFaultReason`, and returns normally so the message is completed. A failure to send that message takes the normal failure path of the handler (a retry has `RetryCount` 1 and runs). A message that started, lost its receiver and is redelivered after the deadline must run: Flowly retries are recognised by `RetryCount`, RabbitMQ redeliveries by the AMQP `redelivered` flag (`MessageProperties.Redelivered`) and Azure Service Bus by its delivery count; InMemory has no redelivery after a crash. A redelivered message that never started may therefore run late; its `Started` overwrites the inferred failure (`EndedAttempt` stays null) and clears its reason.
- *Tracker:* `JobStateRepository.FailJobsNotStartedBeforeDeadline` (maintenance, every minute) fails non-recurring jobs still `Created` with `StartBefore` more than `StartDeadlineGracePeriod` (5 minutes) ago, in one `ExecuteUpdateAsync`. `UpdateJobFailed` applies a failure with `OnlyIfCreated` only to a non-recurring job that is still `Created`, so it never overrides a job that started. The alive signal revival only applies to `Hung job`, not to these reasons.
- *Unreadable body:* `IMessageHandlingStrategy.OnMessageUnreadable` (default interface method, does nothing) is called by `MessageProcessingBackgroundService` before it dead-letters a message whose body cannot be deserialized; an exception from it is logged as a warning and the message is dead-lettered anyway. The job strategy sends `FlowlysysJobFailedMessage` with `Deserialization failed: <message>` and `EndedAttempt = RetryCount` when the message id is a job id; it is a reported end of that attempt (not `OnlyIfCreated`), so a later start of the same attempt does not clear it.
- *Startup warning:* `AddJobHandler` registers `JobStartTimeoutWarningService<TMessage>`, which logs a warning at startup when the effective queue time to live of the job queue (from the provider's `ProviderQueueManifest`, 1 day by default) is shorter than the start timeout. It is skipped on InMemory (no time to live) and on RabbitMQ with `DeadLetterOnMessageExpiration = false` (no `x-message-ttl`). On the Azure Service Bus emulator the effective time to live is capped at 1 hour, which the warning cannot see.

**Hung job detection:** `JobStateRepository.FailHungJobs` fails a `Started`, non-recurring job (fault reason `Hung job`) when the later of `Job.Started` and `JobAliveStatus.LastAliveTimestamp` is more than 30 minutes old (`JobMaintenanceBackgroundService.HungJobThreshold`), in one `ExecuteUpdateAsync`. `Created` jobs are never touched, and a job without a `JobAliveStatus` row is judged by `Started` alone.
- *Alive signal:* `JobMessageHandlingStrategy` sends `FlowlysysJobIsAliveMessage` every 30 seconds while the handler runs (first one after 30 seconds). A send failure is logged and the next signal is sent as usual; it neither ends the signal nor fails the job. `JobIsAliveMessageHandler` handles as many messages concurrently as there are processors (`MaxConcurrentCalls`), because alive messages are independent of each other and their order does not matter.
- *Run time:* Flowly does not fail a job for its run time, but the broker's limit for an unacknowledged delivery applies. How RabbitMQ ends a delivery past its acknowledgement timeout (`consumer_timeout`, 30 minutes by default) was observed to depend on the broker version and queue type (the three observations are listed under "Consumer channel recovery — channel closed or consumer cancelled by the broker" in the RabbitMQ section): RabbitMQ 3.13.7 closed the channel of a classic queue consumer at the timeout; RabbitMQ 4.4.1 did not enforce it on a classic queue in the 164 seconds observed (the attempt simply goes on); RabbitMQ 4.4.1 cancelled a quorum queue consumer between 62 and 82 seconds and left the channel open, until a delivery the cancel had left on the channel exceeded the timeout in turn, which closed the channel as on 3.13.7; other versions and queue types were not observed. When the channel is closed (observation 1), or the consumer connection is lost, the client cancels the delivery token; the alive signal of that attempt ends while a handler that ignores the token keeps running (observed). The completion is not recorded either, even when the handler finishes successfully, because `Completed` is sent with that cancelled token. Flowly logs a channel closed by the broker as an error and resumes consuming the queue on a new channel (for the quorum queue cancellation of observation 3 the token was not observed to be cancelled, so the attempt keeps running and sending alive signals and its `Completed` can be recorded, while Flowly replaces the channel once the cancellation is dispatched, which with one handler at a time is after the running handler has returned, and the redelivered message can start a second run on another consumer of the queue while the first still goes on; after a lost connection the client's automatic recovery restores the consumer and the redelivery waits for a free handler slot of the processor, see "Consumer channel recovery"), so the broker's redelivery runs the job again on another instance, possibly while the first handler is still running, or in this process once consuming has resumed, which waits for the handler running on the channel being replaced (releasing a closed channel waits for it, observed with one handler at a time; after a broker cancel the dispatch of the cancellation waits for it; with several concurrent handlers the replacement waited for every handler still running on the old channel, observed against RabbitMQ 3.13.7 and 4.4.1). The `Started` of that run is a sign of life and corrects a record already marked as hung; the record is marked as hung (`Failed`, 30 minutes after the last signal) only when the redelivered run has not started by then, and stays so until it starts or completes. On Azure Service Bus the lock is renewed for at most 6 hours (`MaxAutoLockRenewalDuration`), after which the message can be delivered again next to the running handler.
- *Delayed retry:* a job waiting for a `[RetryPolicy]` delay is `Started` and runs nowhere, so `OnRetryScheduled` sends one alive message stamped with the scheduled time of the retry, once, after the original message was completed (a process that ends in between loses only this notice). A future alive timestamp keeps the job from being failed until 30 minutes after that time.
- *Ordering:* alive messages can arrive in any order and even before the message that creates the job row, so `JobAliveStatusRepository` inserts a missing row and only ever moves `LastAliveTimestamp` forward.
- *Self-correction:* `Failed` by hung job detection only changes the record and leaves `EndedAttempt` alone. A later `Started` of the same or a later attempt, or a `Completed` of the recorded attempt, overwrites it and clears the fault reason `Hung job`, whatever the timestamps (a `Started` may have waited in a backlog); and a newer alive signal returns it to `Started` too. `JobAliveStatusRepository.SetJobAliveStatus` runs one extra conditional `ExecuteUpdateAsync` on the job only when the message moved `LastAliveTimestamp` forward (inserted or advanced the row), so the common path stays one statement; the update requires a non-recurring `Failed` job with `JobStateRepository.HungJobFaultReason` that is not a reported end (`EndedAttempt` null or lower than `RetryAttempt`) and `Completed` earlier than the alive timestamp, so a backlog of older signals of a job that really died does not revive it, and a future-stamped signal (delayed retry) does. API consumers can briefly see `Failed` and then `Started`. A failure of a missed start deadline is not affected. A record that a short `DeleteFailedJobsAfter` has already removed cannot be corrected.
- *Remaining window:* a working job is shown as `Failed` until it starts again or completes when no sign of life reached the database for 30 minutes: the broker ended the delivery (see *Run time*) or was unreachable for the job service, the alive messages waited more than 30 minutes in a backlog, a retry waited more than 30 minutes in a backlog after its scheduled time, the notice of a delayed retry was lost (it is sent once, and the internal handlers retry for about 10 minutes, so a database outage longer than that while the tracking service runs dead-letters the messages it receives in that time), or the tracking service was down that long and its first maintenance run (one minute after start) came before it had processed the waiting messages.
- *Clocks:* timestamps are stamped by the machines that run the handlers and compared with the clock of the tracking service, so clocks must be synchronized to well within 30 minutes. A handler clock that runs ahead delays the detection by the difference.

**Failure events:** every recorded failure is reported once through `IJobFailureEvents` (`Flowly.Jobs.Telemetry.JobFailureEvents`, singleton registered by job state tracking): a source-generated log event and, when `FlowlyOptions.EnableTelemetry` is set, a counter on the `Flowly` meter. The constants are in `FlowlyInstrumentationConstants`.

- `FailureRecorded` → `flowly.job.failure_recorded`: Warning log (EventId 1 `JobFailureRecorded`, properties `FlowlyEvent`, `FlowlyJobId`, `FlowlyJobType`, `FlowlyFailureKind`, `FlowlyRecurring`, `FlowlyEndedAttempt`) and a counter tagged `flowly.job.type` and `flowly.failure.kind`.
- `HungJobRecovered` → `flowly.job.hung_recovered`: Information log (EventId 2) and a counter tagged `flowly.job.type`. Raised by `JobAliveStatusRepository` when an alive signal returns a `Hung job` to `Started`, and by `UpdateJobCompleted` when a `Hung job` or a recurring run failed as overrun completes.
- Only a transition raises: `UpdateJobFailed` first runs its update with the extra condition `CurrentState != Failed` and raises only when that affected a row; a failure for a job that is already `Failed` is applied by a second update without an event. `FailEach` (hung, start deadline) and the recurring steps fail one row at a time with a conditional update and raise per affected row, so several tracking instances report each failure once.
- Failure kinds (`JobFailureKinds`): `handler` (the strategy's final failure, and a throwing recurring run), `deserialization` (`OnMessageUnreadable`), `start_deadline` (receiver and maintenance), `send_failed` (`JobSubmitter`), `hung` (hung job detection, recurring overrun), `missed` (recurring missed run), `unknown` (`FlowlysysJobFailedMessage.FailureKind` is optional on the wire and null from older senders).

---

### 8. Dead Letter Tracking

Dead letter tracking is opt-in per handler and requires a database backend.

```csharp
// 1. Register persistence layer once
builder.AddSqlServerDeadLetterTracking("ConnectionString");
// or
builder.AddPostgresDeadLetterTracking("ConnectionString");
// or
builder.AddSQLiteDeadLetterTracking("Data Source=deadletters.db");

// 2a. Opt individual handlers in (co-located with the handler registration)
builder.AddMessageHandler<MyMsg, MyHandler>()
       .WithDeadLetterTracking()

// 2b. Standalone tracker project (no consumer on main queue — only monitors the dead-letter sub-queue)
builder.AddDeadLetterSource<MyMsg>();
```

The `connection` parameter accepts either a connection string name from `IConfiguration` (resolved under `ConnectionStrings:`) or a literal connection string — the same convention used by the Jobs backends and transport providers.

**`WithDeadLetterTracking()` vs `AddDeadLetterSource<T>()`:**
- `.WithDeadLetterTracking()` is chained from `AddMessageHandler<T,H>()` — use it when dead letter ingestion runs in the same process as the handler.
- `AddDeadLetterSource<T>()` is called directly on the builder — use it in a standalone `DeadLetterTracker` project where no handler is registered on the main queue. The tracker connects to the transport and monitors dead-letter sub-queues independently of the Receiver.

Calling either method without first registering a persistence layer throws `InvalidOperationException` at startup.

**`AddDeadLetterTrackingClient(connection)`** (each backend package: `Flowly.DeadLetters.SqlServer`/`.Postgres`/`.SQLite`) is the read-only alternative to `Add<Provider>DeadLetterTracking`: it registers only the EF Core data context, repository and `IDeadLetterService` — no ingestion/cleanup/metrics background services and no migration service. Use it in processes that only query, requeue or discard dead letters (e.g. the standalone Dashboard project scaffolded by `flowlyapp --dashboard --deadletter`); the process that runs ingestion owns the schema and migrations.

All three registration methods accept an optional `Action<DeadLetterTrackingOptions>` for automatic cleanup:

```csharp
builder.AddSqlServerDeadLetterTracking("ConnectionString", configure: options =>
{
    options.DeleteRequeuedMessagesAfter = TimeSpan.FromDays(30);
    options.DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(90);
});
```

When set, a `DeadLetterCleanupBackgroundService` will automatically delete messages based on their respective timestamps (`DeleteRequeuedMessagesAfter` acts as a fallback sweeper for orphaned `Requeued` rows whose completion notification never arrives, such as messages handled by an older or non-Flowly consumer). If not set, messages are kept until resolved or discarded. Each cleanup sweep records how many rows it purged via `flowly.deadletter.cleanup.pending_purged` / `flowly.deadletter.cleanup.requeued_purged` — see the telemetry table below. For each `Pending` row purged this way, the sweep additionally emits a per-message `flowly.deadletter.discard` span (with `reason=expired`) exactly as an explicit `IDeadLetterService.Discard` call would, so an expired dead letter is just as traceable back to its original message as one a user discarded by hand — only the aggregate `cleanup.requeued_purged` path (orphaned requeued rows) has no per-row trace correlation, since those messages were already sent onward, not discarded.

**Automatic removal on resolution:** `DeadLetterService.Requeue` stamps `flowly-requeued-dead-letter-id` (defined on `FlowlyMessageProperties` and mapped onto `MessageProperties.RequeuedDeadLetterId` by Azure Service Bus, RabbitMQ and InMemory so it survives retries) with the original dead letter `MessageId`. When a requeued message succeeds in `MessageProcessingBackgroundService` or `EventHandlerBackgroundService`, after `receivedMessage.Complete()` the receiver invokes `IRequeuedDeadLetterNotifier.NotifySucceeded(providerName, deadLetterId)` best-effort (never failing the handled message) to publish `FlowlysysDeadLetterRequeueSucceededMessage` (`IFlowlySystemMessage`) on the same provider. `AddDeadLetterTracking` (and `WithDeadLetterTracking` / `AddDeadLetterSource` for providers added later) registers `DeadLetterRequeueSucceededHandler` per queue-capable provider (skipping stream-only providers, deduplicated per provider, using `HandlerStepRunner.None` so user handler steps do not intercept it, and adding a `DeferredQueueRegistration` with `IsSystemQueue = true` to `ProviderQueueManifest` so startup topology creation, `flowly` CLI and Aspire discover it automatically; `AddDeadLetterReadAccess` does not register it). The handler calls `IDeadLetterRepository.DeleteResolvedRequeued` (idempotent; projects audit metadata with `AsNoTracking` then runs `ExecuteDeleteAsync`) and emits `IDeadLetterEvents.DeadLetterRequeueSucceeded` (Information log + `flowly.deadletter.requeue_succeeded` counter). If a requeued message fails and is dead-lettered again, `DeadLetterRepository.PersistBatch` reads `flowly-requeued-dead-letter-id` from incoming messages and atomically deletes the superseded `Requeued` row(s) in the same database transaction as inserting the new `Pending` row(s).

**How it works:** For each opted-in queue, a `DeadLetterIngestionBackgroundService` reads from the broker's dead letter sub-queue, persists to the DB, then explicitly completes the message. On DB failure the message is abandoned, the service pauses for 5 seconds before polling again, and the message reappears on the next poll. During a database or broker outage, `DeadLetterIngestionBackgroundService`, `EventSubscriptionDeadLetterIngestionBackgroundService`, `DeadLetterBatchIngestor`, `DeadLetterCleanupBackgroundService`, `DeadLetterIngestionHealthBackgroundService` and `DeadLetterIngestionHealthChecker` all log through the shared `RepeatedFailureLog` in core `Flowly` (first failure with the exception, a one-line reminder at most every 5 minutes, and one line on recovery). `DeadLetterCleanupBackgroundService.RunCleanup` isolates its two steps (purging requeued rows and purging expired pending rows) so a failure in one does not skip the other, and `DeadLetterIngestionHealthChecker.CheckAll` isolates each queue and event subscription check so a failure on one does not prevent checking the rest.

**Managing dead letters — use `IDeadLetterService`:**

```csharp
// Inject IDeadLetterService — never use IDbContextFactory<DeadLetterDataContext> directly
await deadLetterService.Requeue(messageId, requeuedBy: "user@example.com");
await deadLetterService.Requeue(messageId, "user@example.com", replacementMessageBody: """{"orderId":42}""");   // fix and requeue
await deadLetterService.Discard(messageId);

// Filtered, paged read: the database filters, orders (newest first, MessageId as tie-breaker) and pages
var page = await deadLetterService.QueryDeadLetters(new DeadLetterQuery { QueueName = "orders", Status = DeadLetterStatus.Pending, Skip = 0, Take = 50, IncludeTotalCount = true });
```

`QueryDeadLetters(DeadLetterQuery, ct)` returns a `DeadLetterPage(Items, TotalCount)`; prefer it over `GetDeadLetters()`, which loads every tracked record. `DeadLetterQuery` (all optional): `ProviderName`, `QueueName`, `SubscriptionName`, `Status`, `MessageId` (exact matches, text case sensitivity follows the database collation), `Skip` and `Take` (non-negative; `Take` `null` = `DeadLetterQuery.DefaultTake`, 100, applied in `DeadLetterRepository.ReadPage` and `DeadLetterQueryEvaluator` through the internal `EffectiveTake`; an explicit `Take` has no cap in the service, the 1000 cap is enforced by the Management API and Dashboard endpoints; `GetDeadLetters()` still loads everything) and `IncludeTotalCount` (adds one count query; `TotalCount` is `null` otherwise). It is a default interface member: a custom `IDeadLetterService` that does not implement it keeps working, falling back to `GetDeadLetters()` plus in-memory filtering, ordering and paging with the same result (`DeadLetterQueryEvaluator`). `DeadLetterService` implements it through `IDeadLetterRepository.Query` (`AsNoTracking`, one `SELECT` with `WHERE`/`ORDER BY`/`OFFSET`/`LIMIT`, plus a `COUNT` only when requested).

**Requeue with a replacement body.** `IDeadLetterService.Requeue(messageId, requeuedBy, replacementMessageBody, ct)` is a default interface member next to the existing `Requeue(messageId, requeuedBy = null, ct)`: without a replacement it delegates to the existing requeue, with one it throws `NotSupportedException`, so custom implementers compile and behave as before; `DeadLetterService` implements both (the old overload forwards with `null`). `IDeadLetter.ReplacementMessageBody` is a default interface property returning `null`. The service loads the record, checks it is `Pending` (404/409 semantics unchanged, checked before the replacement is validated; a non-pending record throws the public `DeadLetterStatusConflictException : InvalidOperationException`, which is the only exception the Management API maps to 409, so other `InvalidOperationException`s such as a missing provider or a client without event support propagate as server errors), validates the replacement with `ReplacementMessageBodyValidator` (not null-or-whitespace, at most 256 KiB as UTF-8, valid JSON when the stored body parses as JSON; failures throw the public `InvalidReplacementMessageBodyException : ArgumentException`), republishes `replacementMessageBody ?? MessageBody` with the stored properties (retry count removed, `flowly-target-subscription` for event subscription dead letters, so the content type and properties are the stored ones) and a new message id (the `SendRawMessage` of the queue senders requeue uses, RabbitMQ, Azure Service Bus and InMemory, assigns a fresh `Guid`: the id is the primary key of the `DeadLetters` table and the original record stays under its id, so reusing it would make the ingestion skip the next dead letter of the requeued message as already known; the ingestion keeps the broker message's id when present — keeping it idempotent across re-reads of the same broker message — and only generates a fresh `Guid` when the broker message has no id, such as a RabbitMQ message published without a `MessageId` by another client), and claims the record before publishing with `IDeadLetterRepository.MarkAsRequeued(messageId, requeuedBy, replacementMessageBody)`, one conditional `ExecuteUpdateAsync` (`Status == Pending`) that sets status, `RequeuedAt`, `RequeuedBy` and `ReplacementMessageBody` and returns whether it updated a row; a lost claim throws `DeadLetterStatusConflictException` without publishing, so concurrent requeues publish at most once. A failed publish calls `RevertRequeued` (conditional on `Requeued`, uses `CancellationToken.None`) which restores `Pending` and clears the three fields; `Discard` uses `DeletePending`, conditional on `Pending`, so it cannot delete a record whose requeue is in flight (a process crash between claim and publish leaves the record `Requeued` without a publish). `MessageBody` is never modified. The Dashboard's `POST api/dead-letters/{messageId}/requeue` reads an optional JSON body `{ "messageBody": "..." }` by hand (only when the request has a JSON content type), not through a bound parameter: a bound optional body adds accepts-metadata to the endpoint and a bodiless POST, which is what the previous SPA sent, would no longer match the route. The Dashboard answers `400` with the reason for a rejected replacement or malformed JSON, and its SPA sends `messageBody` only when the operator changed the text area. The `AddReplacementMessageBody` migration (nullable `nvarchar(max)`/`text`/`TEXT`) exists in each of `Flowly.DeadLetters.SqlServer`, `.Postgres` and `.SQLite` and is covered by tests in `Flowly.DeadLetters.Tests` (no pending model changes, column definition; SQLite also applied on a fresh database and on top of the initial migration).

**`MessageHandler<T>` and `EventHandlerBase<TEvent>` handlers support dead letter tracking.** Job handlers use the job DB as the failure record. Recurring jobs re-trigger via the scheduler. Batch handlers do not support dead letter tracking.

**Database entities (EF Core):**

| Column | Type | Notes |
|---|---|---|
| `MessageId` | `string(1000)` | Primary key |
| `ProviderName` | `string(200)?` | The transport provider (as registered) the message was dead-lettered on; `IDeadLetter.ProviderName` is a default interface property returning `null`. `null` only for rows written before the column existed and not backfilled. Requeue publishes to it |
| `QueueName` | `string(200)` | For queue-based DL: the queue name. For event-based DL: the topic name (used as routing target on requeue) |
| `SubscriptionName` | `string(200)?` | Set for event subscription dead letters; identifies which subscriber dead-lettered the event |
| `MessageBody` | `string` | Raw body, never deserialized at ingestion |
| `MessageProperties` | `string` | JSON of all application properties |
| `DeadLetteredAt` | `DateTimeOffset` | Broker-reported enqueue time |
| `DeadLetterReason` | `string(500)` | Broker-provided reason |
| `DeadLetterErrorDescription` | `string(2000)` | Broker-provided detail |
| `Status` | enum | `Pending / Requeued` (`Requeued` rows are removed once processing succeeds or replaced if dead-lettered again) |
| `RequeuedAt` | `DateTimeOffset?` | Set when status → Requeued |
| `RequeuedBy` | `string(200)?` | Audit field |
| `ReplacementMessageBody` | `string?` | The corrected body that was republished instead of `MessageBody`; `null` when the message was requeued as stored or not requeued. Recorded only after the republish succeeded; `MessageBody` keeps the original |

**Same name on two providers.** Ingestion is keyed on (provider, queue) and, for events, (provider, topic, subscription): the duplicate guards in `WithDeadLetterTracking<TMessage>`, `AddDeadLetterSource<TMessage>` and `WithDeadLetterTracking<TEvent>` compare the provider and the names case-insensitively (`ProviderNames.AreEqual`, `StringComparison.OrdinalIgnoreCase`), so a second provider's queue is no longer skipped. `DeadLetterIngestionSettings` and `EventSubscriptionDeadLetterIngestionSettings` already carried the provider; the ingestion services pass it through `IDeadLetterBatchIngestor` to `IDeadLetterRepository.SaveBatch`/`SaveBatchForSubscription`, which store it, and the stall check `GetLastIngestionTime` is per provider (a row without provider counts for every provider). The primary key stays `MessageId` (broker-assigned, so unique in practice); requeue and discard therefore still take only the message id, and requeue publishes to `IDeadLetter.ProviderName`, falling back to `DeadLetterService.ResolveProviderName` (ingestion setting for the queue, then the primary provider) for a row without one. The `AddProviderName` migration (nullable `nvarchar(200)`/`character varying(200)`/`TEXT`) exists in each backend; `MigrationHostedService` follows `MigrateAsync` with `IDeadLetterRepository.BackfillProviderName(provider, queue, subscription)` once per registered `DeadLetterIngestionSettings` and `EventSubscriptionDeadLetterIngestionSettings`, which sets that setting's provider on the rows with a null provider and a case-insensitively matching queue (or topic and subscription), so the first matching registration wins and it reproduces the routing `ResolveProviderName` gave before. Rows no setting of the host matches stay null (also with `enableMigrations: false` and in `AddDeadLetterTrackingClient` hosts), which the requeue fallback covers. A requeue calls `GetClient(ProviderName)`, so the operating host must register the provider under the same name as the ingesting host. The `ProviderName` filter is case-insensitive in the database too (`ToLower` comparison), matching the in-memory evaluator.

When `SubscriptionName` is set, the record is an event subscription dead letter. The `QueueName` field holds the topic name. On requeue, the message is re-published to the topic with `flowly-target-subscription` set to `SubscriptionName`, so only the originating subscription receives it. To distinguish event dead letters from queue dead letters in queries, check `SubscriptionName IS NOT NULL`.

**OpenTelemetry instrumentation for dead letter operations (requires `EnableTelemetry = true`):**

| Signal | Name | Kind | Tags | Notes |
|---|---|---|---|---|
| Span | `flowly.deadletter.requeue {queueName}` | Internal | `messaging.destination.name`, `messaging.message.id` | Carries an `ActivityLink` to the original message's trace when `traceparent` is present in the stored `MessageProperties` |
| Span | `flowly.deadletter.discard {queueName}` | Internal | `messaging.destination.name`, `messaging.message.id` | Carries an `ActivityLink` to the original message's trace when `traceparent` is present |
| Counter | `flowly.deadletter.requeued` | — | `messaging.destination.name` | Incremented on every successful requeue |
| Counter | `flowly.deadletter.discarded` | — | `messaging.destination.name`, `reason` (`user_initiated` / `expired`) | Incremented on every successful discard |
| Gauge | `flowly.deadletter.pending` | — | — | Current count of `Pending` dead letters; polled every 60 s |
| Counter | `flowly.deadletter.recorded` | — | `messaging.destination.name` (queue, or `topic/subscription`) | Incremented by `IDeadLetterEvents.DeadLetterRecorded` (`DeadLetterRepository.SaveBatch` / `SaveBatchForSubscription`) for each newly inserted record only, together with a Warning log event (EventId 1 `DeadLetterRecorded`, properties `FlowlyEvent`, `FlowlyMessageId`, `FlowlyProvider`, `FlowlyDestination`; the dead-letter reason is left out because it can hold exception text) that is written whether or not telemetry is enabled |
| Counter | `flowly.deadletter.requeue_succeeded` | — | `messaging.destination.name` (queue, or `topic/subscription`) | Incremented by `IDeadLetterEvents.DeadLetterRequeueSucceeded` (`DeadLetterRequeueSucceededHandler`) when a requeued dead letter succeeds and is removed from the store, together with an Information log event (EventId 2 `DeadLetterRequeueSucceeded`, properties `FlowlyEvent`, `FlowlyMessageId`, `FlowlyProvider`, `FlowlyDestination`, `FlowlyRequeuedBy`) written whether or not telemetry is enabled |
| Counter | `flowly.deadletter.cleanup.pending_purged` | — | — | Aggregate count of `Pending` dead letters purged by `DeadLetterCleanupBackgroundService` for exceeding `DeleteDeadLetteredMessagesAfter`; recorded once per cleanup sweep (the sweep deletes in batches of 500 and holds only one batch's ids, queue names and properties in memory at a time), not tagged per queue. Each purged row also gets its own `flowly.deadletter.discard` span and `flowly.deadletter.discarded` (`reason=expired`) increment — see below |
| Counter | `flowly.deadletter.cleanup.requeued_purged` | — | — | Aggregate count of stale `Requeued` audit-trail rows purged by `DeadLetterCleanupBackgroundService` for exceeding `DeleteRequeuedMessagesAfter`; recorded once per cleanup sweep, not tagged per queue. No per-row telemetry — these rows were already requeued (sent onward), so purging them isn't a discard |

The `ActivityLink` on both span types lets you navigate from the management operation (e.g. a dashboard requeue, an explicit discard, or a retention-driven expiry) back to the original message processing trace. Multiple requeues/discards all link to the original trace — they do not chain to each other.

---

### 9. Queue Configuration

#### Queue name resolution

The queue name is owned by the **message contract**, not the handler. Resolution goes through `ITopologyNameResolver`, with `KebabCaseTopologyNameResolver` as the built-in default. It resolves in this order:

1. `[QueueName("explicit-name")]` attribute on the message type
2. Auto-generated from the message type name: split PascalCase on capital letters, join with `-`, lowercase, strip a trailing `Message` suffix

Examples of auto-generation:

| Type name | Queue name |
|---|---|
| `ProcessOrder` | `process-order` |
| `SomeQueryMessage` | `some-query` |
| `RebuildSearchIndexMessage` | `rebuild-search-index` |

Both built-in resolvers also resolve event topic names (`ResolveEventName<TEvent>()`) and subscription names (`ResolveSubscriptionName<THandler>()`):

| Resolver | Separator | Example | Idiomatic for |
|---|---|---|---|
| `KebabCaseTopologyNameResolver` | `-` | `process-order` | Default; Azure Service Bus |
| `DotCaseTopologyNameResolver` | `.` | `process.order` | RabbitMQ |

Both are in the `Flowly.MessageInfrastructure` namespace. The RabbitMQ project templates automatically register `DotCaseTopologyNameResolver` via `options.WithTopologyNameResolver<DotCaseTopologyNameResolver>()`.

A custom resolver can be registered via `FlowlyOptions.WithTopologyNameResolver<TResolver>()`. The resolver is available via `IFlowlyBuilder.TopologyNameResolver`. **Resolvers must have a public parameterless constructor** — resolution happens at registration time, before the DI container exists, so constructor injection is not available.

#### Handler-level queue attributes

These attributes go on the **handler** class and control infrastructure settings for the queue:

| Attribute | Purpose | Default |
|---|---|---|
| `[DefaultMessageTimeToLive("d.hh:mm:ss")]` | Message TTL | 1 day |
| `[LockDuration("hh:mm:ss")]` | Peek-lock duration | 5 min |
| `[DeadLetterOnMessageExpiration]` | Dead-letter on TTL | true |
| `[RetryPolicy(maxRetries, delaySeconds)]` | Retry on failure | 0 retries |
| `[MaxConcurrentCalls(n)]` | Messages processed in parallel | 1 |
| `[BatchProcessing(max, waitSec)]` | Enable batching | — |
| `[StreamStartPosition(kind)]` | Sets `First`/`Last` start position for `MessageStreamHandler<T>` | — |
| `[RecurringJob("desc", "cron")]` | CRON expression | — |

See [docs/attributes-reference.md](../attributes-reference.md) for every Flowly attribute — including the message/event contract ones (`QueueName`, `EventName`, `ProviderAffinity`) — in one consolidated table.

Alternatively override `Configure(HandlerQueueOptions options)` in the handler class.

**Queue topology creation** is collected per provider in `ProviderQueueManifest` via `DeferredQueueRegistration` entries (duplicates are merged per provider; conflicting settings for the same queue name throw `InvalidOperationException`). At startup, `QueueRegistrarHostedService` resolves `IQueueDescription` instances from each manifest and provisions them once through `IMessagingTopologyCreator`.

Registering an `IMessagingTopologyCreator` is optional, in the same way an `IEventTopologyCreator` is: a stream-only provider that creates no queues (Azure Event Hubs) does not call `TransportRegistrationHelper.RegisterTopologyCreators` and registers none. `QueueRegistrarHostedService` looks the creator up with `IMessagingTopologyCreatorRegistry.TryGetCreator(providerName)`; when topology creation is on and the provider has none, it skips queue topology creation for that provider (debug log) and continues with the event topology step, and it never throws for the missing creator. `IMessagingTopologyCreatorRegistry` has the same shape as `IEventTopologyCreatorRegistry`: `Register` and a required `TryGetCreator` that returns `null` for an unknown provider (there is no throwing `GetCreator`), so a hand-written registry implements both members. Validators are unaffected: they run exactly when topology creation is off for the provider. A stream and its partition count or retention are not described by the queue description; they come from `StreamQueueManifest`.

The Azure Service Bus implementation of `IMessagingTopologyCreator` creates queues via `ServiceBusAdministrationClient`. It checks `QueueExistsAsync` before calling `CreateQueueAsync`, so existing queues are left untouched. When running against the emulator (namespace starts with `localhost` or `127.0.0.1`), topology creation throws — queues must be pre-created using `flowly azure-service-bus emulator-config`.

---

### 10. Core Interface Reference

```
ITransportClient                       // root of every transport client; implement it via the capability interfaces below
  MessagingSystem                      // e.g. "rabbitmq", used to tag telemetry

IMessageBusClient : ITransportClient   // queue-based messaging capability; not implemented by a stream-only transport
  CreateProcessor<T>(queue, options) → IMessageBusProcessor<T>
  CreateReceiver(queue)              → IMessageBusReceiver
  CreateMessageBusSender(queue)      → IMessageBusSender
  CreateExecutionLaneProcessor(...)  → IExecutionLaneProcessor
  CreateDeadLetterReceiver(queue)    → IDeadLetterReceiver
  GetDeadLetterMessageCount(queue, ct) → long

IStreamCapableMessageBusClient : ITransportClient   // optional; RabbitMQ + InMemory + Azure Event Hubs; a stream-only transport (Azure Event Hubs) implements only this
  CreateStreamProcessor<T>(queue, startPosition, options) → IMessageBusProcessor<T>
  CreateStreamSender(queue)          → IMessageBusSender   // default: delegates to IMessageBusClient.CreateMessageBusSender; stream-only transports must override

IPartitionedStreamCapableMessageBusClient : IStreamCapableMessageBusClient   // optional; RabbitMQ + InMemory + Azure Event Hubs
  CreatePartitionedStreamConsumer<T>(queue, partitionCount, resolveStartPosition, options, logger) → IPartitionedStreamConsumer<T>

IMessageBusClientRegistry              // holds one ITransportClient per provider name, in registration order
  PrimaryProviderName                  → string                  // first registered provider that supports queue-based messaging; throws when there is none
  GetClient(provider)                  → IMessageBusClient       // throws for a stream-only provider
  GetTransportClient(provider)         → ITransportClient
  GetClient<TCapability>(provider)     // extension; throws "does not support <capability>" naming the provider

IMessageBusSender
  SendMessage<T>(message, properties)     // properties carry RetryCount + ScheduledEnqueueTime
  SendEmptyMessage(properties)

IMessageBusProcessor<T>
  event ProcessMessage
  event ProcessError
  StartProcessingMessages() / StopProcessing()

IReceivedMessage<T>
  Body / Properties
  Complete(ct)         // explicit ACK
  DeadLetter(reason, ct)

IDeadLetterReceiver
  ReceiveMessages(max, waitTime, ct)
  CompleteMessage(msg, ct)
  AbandonMessage(msg, ct)

IMessagingTopologyCreator              // optional per provider; a stream-only transport registers none
  CreateTopology(queueDescriptions)

IEventCapableMessageBusClient          // optional, implemented by ASB + RabbitMQ clients
  CreateEventPublisher(topicOrExchange) → IMessageBusSender
  CreateEventProcessor<T>(topic, subscription, options) → IMessageBusProcessor<T>
  CreateEventRetrySender(topic, subscription) → IMessageBusSender
  CreateEventSubscriptionDeadLetterReceiver(topic, subscription) → IDeadLetterReceiver
  GetEventSubscriptionDeadLetterMessageCount(topic, subscription, ct) → long

IEventTopologyCreator
  CreateEventTopology(eventDescriptions, ct)

IEventSender
  RaiseEvent<TEvent>(event, ct)

IEventContext<TEvent>
  Event / MessageId / CorrelationId / EnqueuedAt
```

---

### 11. Flowly.Tool CLI

Installed as a .NET global tool (`flowly`). For `azure-service-bus` subcommands, the tool requires a `Configuration` subclass (a.k.a. `Flowly.Configuration`) in the target assembly (or falls back to host-based discovery for inline `AddFlowly()` configurations). The `docker-compose` command works with both styles — it detects transports and database providers from build output DLL presence, not assembly introspection.

```bash
# Pack and install locally
dotnet pack Flowly.Tool/Flowly.Tool.csproj -c Release
dotnet tool install --global --add-source ./Flowly.Tool/bin/Release Flowly.Tool

# Generate docker-compose.yml with all local dev dependencies (RabbitMQ, ASB emulator, DB)
# Detects transports from Flowly.AzureServiceBus.dll / Flowly.RabbitMQ.dll in the build output
# Detects DB providers from Flowly.Jobs.SqlServer.dll / Flowly.DeadLetters.Postgres.dll /
# Flowly.MessageStreams.SqlServer.dll / Flowly.MessageStreams.Postgres.dll etc.
# When ASB is detected, also generates sbconfig.json alongside the output file
flowly docker-compose --project ./Sender --project ./Receiver --output docker-compose.yml

# Or pipe to stdout
flowly docker-compose --project ./Sender --project ./Receiver > docker-compose.yml

# Discover queues from a project
flowly azure-service-bus queues --project ./MyProcessor

# Generate Azure Service Bus emulator config
flowly azure-service-bus emulator-config \
  --project ./MyProcessor \
  --namespace EmulatorNamespace \
  --output ./servicebus-config.json

# Generate Bicep IaC
flowly azure-service-bus bicep \
  --project ./MyProcessor \
  --service-bus-namespace-name sb-flowly \
  --output ./queues.bicep

# Generate Aspire bootstrap code
flowly azure-service-bus aspire-code \
  --project ./MyProcessor \
  --connection-name EmulatorNamespace \
  --output ./aspire-bootstrap.cs
```

Multiple `--project` flags aggregate queues across projects.

**Standard Docker images** — always use these exact image tags when writing or generating Docker Compose files:

| Service | Image |
|---|---|
| RabbitMQ (with management UI) | `rabbitmq:4-management` |

---

### 12. Project Templates (`Flowly.Templates`)

Install the template pack once to scaffold new Flowly services with `dotnet new`:

```bash
dotnet new install Flowly.Templates
```

#### `flowlyaspireapp` — scaffold a complete Aspire-based send/receive solution

Generates a full .NET Aspire solution — AppHost, ServiceDefaults, Messages library, Sender, and Receiver — pre-wired for the chosen transport. OpenTelemetry is **always enabled** (unconditional; the Aspire dashboard depends on it). No docker-compose or sbconfig.json is generated; Aspire provisions and manages all infrastructure.

```bash
dotnet new flowlyaspireapp --transport <value> [options] -n <SolutionName>
```

| Transport | Alias | Generated output |
|---|---|---|
| `rabbitmq` | `rmq` | AppHost + ServiceDefaults + Messages + Sender + Receiver |
| `azureservicebus` | `asb` | same; AppHost uses `AddFlowly(receiver)` to discover queues |
| `eventhubs` | `eh` | AppHost + ServiceDefaults + Messages + Sender + Receiver, a stream solution (implies `--stream`; Aspire runs the Event Hubs emulator and an Azure Storage emulator) |
| `inmemory` | `inm` | AppHost + ServiceDefaults + `App/` (single-project, in-process) |

Supports the same optional flags as `flowlyapp` — `--callhandler`/`--call`, `--streamhandler`/`--stream`, `--partitions <n>`, `--stream-checkpoint <sqlserver|postgres|sqlite>`, `--jobtracking`/`--jobs`, `--deadlettertracking`/`--deadletter`, `--db sqlserver|postgres|sqlite`, `--dashboard` — with these differences:

- `--jobs` and `--deadletter` each scaffold a **dedicated project** (`JobTracker`, `DeadLetterTracker`) that owns the DB persistence, mirroring `flowlyapp`. The Receiver stays a pure message-processing worker. InMemory keeps everything in `App`.
- `--db sqlserver` / `--db postgres` causes the AppHost to provision the DB resource and pass it to the appropriate tracker project via `WithReference`.
- `--db sqlite` does not require an Aspire resource; the connection string is in `appsettings.Development.json` of the relevant tracker project.
- `--stream-checkpoint sqlserver`/`postgres` provisions a `MsgStreamDb` AppHost database (`sqlServer.AddDatabase("MsgStreamDb")`/`postgres.AddDatabase("MsgStreamDb")`) off the same resource `--db` already provisions when the engine matches, referenced into the Receiver via `WithReference`/`WaitFor` alongside the transport reference; `--stream-checkpoint sqlite` gets a static connection string in the Receiver's `appsettings.Development.json` instead, no AppHost resource.
- For ASB, `CreateTopology = false`; Aspire creates queues via `azureServiceBus.AddFlowly(receiver)`, `azureServiceBus.AddFlowly(jobTracker)`, and `azureServiceBus.AddFlowly(deadLetterTracker)` — one call per project.
- For Azure Event Hubs (`--transport eventhubs`), `CreateTopology = false` (Flowly never creates event hubs); the AppHost declares the event hub, its partition count and the consumer group, runs the emulator with `RunAsEmulator()` and adds an Azure Storage emulator whose `PartitionOwnership` blob service the Receiver uses for partition ownership. `--call`, `--jobs` and `--deadletter` are rejected. Details under `flowlyapp` below.
- For RabbitMQ, `CreateTopology = true` (Aspire Hosting does not manage RabbitMQ queue topology) and `DotCaseTopologyNameResolver` is registered automatically.
- For RabbitMQ with `--partitions <n>` (Super Streams), the AppHost additionally bind-mounts `enabled_plugins`/`rabbitmq.conf` into the RabbitMQ container (enabling the `rabbitmq_stream`/`rabbitmq_stream_management` plugins) and pins a `stream` endpoint at host/container port `5552` via `.WithEndpoint(name: "stream", port: 5552, targetPort: 5552)` — mirroring what `flowlyapp`'s `docker-compose.yml` does. `RabbitMqConnectionPool` connects to the Stream protocol port on the same host as the AMQP connection, defaulting to `5552`; pass `streamPort:` to `UseRabbitMq(...)` if the deployment publishes a different port (the scaffolded templates always pin `5552`, so this only matters if you edit the generated infrastructure).
- For `--call` with ASB, `azureServiceBus.AddFlowly(sender)` is also called to register the reply queues; the instance name is read from the `InstanceName` override on the sender's configuration class (`FlowlyDesignTimeFactory.InstanceName`).

Run everything with: `dotnet run --project MyApp.AppHost`

**Aspire CLI bundle mode:** the AppHost `.csproj` sets `<AspireUseCliBundle>true</AspireUseCliBundle>` (matching Microsoft's own 13.x templates; replaces the former explicit `<IsAspireHost>`, which the SDK sets anyway) and the template root carries `aspire.config.json` pointing at `MyAspireApp.AppHost/MyAspireApp.AppHost.csproj`. In this mode `dotnet run` delegates to `aspire run` using the `aspire` on PATH or, failing that, `dnx --yes Aspire.Cli` (ships with the .NET 10 SDK; restores the CLI from NuGet on first run). Dashboard and DCP then come from the CLI bundle instead of the `Aspire.Dashboard.Sdk`/`Aspire.Hosting.Orchestration` NuGet packages. With `AspireUseCliBundle=false` (the SDK default) the build emits `ASPIRE010`. `launchSettings.json` uses the `ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL`/`ASPIRE_RESOURCE_SERVICE_ENDPOINT_URL` variable names (the older `DOTNET_*` names are still accepted by Aspire).

**Aspire SDK version:** `Aspire.AppHost.Sdk` and every `Aspire.*` package in the AppHost are pinned to one Aspire release (currently 13.6.5) — they must always move together. `ServiceDefaults/Extensions.cs` is a copy of the Microsoft-generated boilerplate (Aspire 13.6.5, comments stripped) and can be regenerated with `dotnet new aspire-servicedefaults` if Aspire upgrades.

---

#### `flowlyapp` — scaffold a complete send/receive solution

Generates a full solution — Messages library + Sender + Receiver — matching the quickstart guides exactly. Includes `docker-compose.yml` (and `sbconfig.json` for ASB).

```bash
dotnet new flowlyapp --transport <value> [options] -n <SolutionName>
```

| Transport | Alias | Generated output |
|---|---|---|
| `rabbitmq` | `rmq` | `MyApp.slnx` + Messages + Sender + Receiver + `docker-compose.yml` |
| `azureservicebus` | `asb` | same + `sbconfig.json` |
| `eventhubs` | `eh` | same + `docker-compose.yml` with the Event Hubs emulator and Azurite + `ehconfig.json`; a stream solution (implies `--stream`) |
| `inmemory` | `inm` | `MyApp.slnx` + `App/` (single-project, no docker) |

Optional flags:

| Flag | Alias | Description |
|---|---|---|
| `--callhandler` | `--call` | Scaffold the main message as an RPC-style call/response. `MyMessage` implements `IReturns<MyReturnMessage>`; Sender uses `IMessageCaller.Call` and blocks for the response; Receiver uses `CallHandler<MyMessage, MyReturnMessage>`. Sender `FlowlyConfiguration` overrides `InstanceName` as `"sender"`. For ASB, `sbconfig.json` includes a reply queue for the Sender. |
| `--streamhandler` | `--stream` | Scaffold the main message as an append-only, replayable stream. `MyMessage` gets `[StreamRetention(maxAgeSeconds: 604800, maxLengthBytes: 500_000_000)]`; Sender uses `IMessageRecorder.Record`; Receiver uses `MessageStreamHandler<MyMessage>` with `[StreamStartPosition(StreamStartPositionKind.First)]`. RabbitMQ, InMemory or Azure Event Hubs (no ASB stream primitive; always on for `--transport eventhubs`, where `[StreamRetention]` carries only `maxAgeSeconds` because Event Hubs has no byte limit and would warn at startup); incompatible with `--call`. |
| `--partitions <n>` | | Partition the stream into `n` independent, ordered sub-logs via `[StreamPartitions(n)]` on `MyMessage`, and demonstrate a rotating `partitionKey` on `IMessageRecorder.Record` in the Sender. `0` (default) = non-partitioned. Requires `--stream`. On RabbitMQ this scales out across running instances (broker-coordinated Single Active Consumer); on InMemory it's parity/local-dev only (a single process owns every partition). On RabbitMQ, the generated `docker-compose.yml` also publishes the Stream protocol port (`5552`) and enables the `rabbitmq_stream` plugin needed for partitioned consumption. On Azure Event Hubs, `ehconfig.json` declares the event hub with exactly `n` partitions. |
| `--stream-checkpoint <value>` | | Add built-in message stream checkpoint persistence (`sqlserver`/`postgres`/`sqlite`) to the Receiver: `Add<Provider>MessageStreamPersistence("MsgStreamDb")` + `UseMessageStreamCheckpoint<MyMessage>()`, a matching `MsgStreamDb` connection string, and (SQL Server/PostgreSQL) a `docker-compose.yml` container — reused when `--db` already provisions the same engine, rather than a duplicate container. Requires `--stream` and `--transport rabbitmq` or `--transport eventhubs` (where `--stream` is implied) (checked via the `isEnabled` template-engine gate on `transport` only, since `isEnabled` expressions can't reliably reference another conditionally-enabled symbol like `stream`/`streamhandler` — the actual code generation is separately gated on `UseStream` too); has no effect when passed without `--stream`, the same silent-no-op behavior `--db` already has without `--jobs`/`--deadletter`. |
| `--jobtracking` | `--jobs` | Add job state tracking. Adds `ProcessJobMessage`/`ProcessJobHandler`/`JobSubmitterService` and a dedicated `JobTracker` infrastructure project (RabbitMQ/ASB). InMemory keeps everything in `App`. Requires `--db`. |
| `--deadlettertracking` | `--deadletter` | Add dead-letter tracking. Adds `DeadLetterSampleMessage`/`DeadLetterSampleMessageHandler` (with `[RetryPolicy]`), `FailingMessageSenderService`, and a dedicated `DeadLetterTracker` infrastructure project (RabbitMQ/ASB). The Receiver handles domain messages; `DeadLetterTracker` monitors dead-letter sub-queues and persists failed messages to the DB via `AddDeadLetterSource<T>()`. InMemory keeps everything in `App`. Requires `--db`. |
| `--opentelemetry` | `--otel` | Add `Flowly.OpenTelemetry` instrumentation. No exporter — signals are collected but not emitted unless `--otel-export` is also specified. Each instrumented project passes a default service name to `AddFlowlyOpenTelemetry(serviceName)` — `<Solution>.Sender`, `<Solution>.Receiver`, `<Solution>.Dashboard`, `<Solution>.DeadLetterTracker`, or just `<Solution>` for the InMemory `App` (the `JobTracker` project has no OpenTelemetry wiring) — so Jaeger/Zipkin show real application names; `OTEL_SERVICE_NAME` or a `service.name` entry in `OTEL_RESOURCE_ATTRIBUTES` overrides it. HTTP-hosting projects (Sender, Dashboard, InMemory `App` with `--dashboard`) also register `AddAspNetCoreInstrumentation()` so each request is a span. |
| `--otel-export <value>` | `--oe` | Add `Flowly.OpenTelemetry` instrumentation **and** wire an exporter. Values: `default` (OTLP, activated when `OTEL_EXPORTER_OTLP_ENDPOINT` env var is set); `jaeger` (OTLP unconditional, sets `OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317` in launchSettings and adds a Jaeger v2 container to `docker-compose.yml`); `zipkin` (Zipkin exporter, adds a Zipkin container to `docker-compose.yml`). Implies `--otel`. |
| `--dashboard` | | Scaffold a standalone `Dashboard/` project — a minimal `WebApplication` that calls `AddFlowlyDashboard()` / `UseFlowlyDashboard()` and serves the management UI at `/`. Port is randomly assigned per instantiation (HTTP 5000–5300, HTTPS 7000–7300 for `flowlyapp`; HTTP 5400–5499, HTTPS 7400–7499 for `flowlyaspireapp`) via `Dashboard/Properties/launchSettings.json` — there is no fixed default. The Receiver stays a pure background worker. For InMemory the dashboard is embedded in `App/` instead. With `--stream` the dashboard, standalone or embedded, does not offer the stream message on its submit page, and without `--jobs` or `--deadletter` it has no submit page at all: with no submitters and no job or dead letter store it shows no data and opens on an empty Jobs page. |
| `--db sqlserver` | | SQL Server backend |
| `--db postgres` | | PostgreSQL backend |
| `--db sqlite` | | SQLite backend |

Connection string names: `FlowlyJobs` (job tracking), `FlowlyDeadLetters` (dead-letter tracking), `MsgStreamDb` (message stream checkpoint persistence).

For RabbitMQ, `CreateTopology = true` and `DotCaseTopologyNameResolver` is registered automatically in each project's `Program.cs` (dot-case naming is idiomatic for RabbitMQ). For ASB, Azure Event Hubs and InMemory, `KebabCaseTopologyNameResolver` (the default) is used.

**Azure Event Hubs (`--transport eventhubs`/`eh`)** is a stream-only transport (`Flowly.AzureEventHubs`): the template always scaffolds the `MessageStreamHandler<MyMessage>`/`IMessageRecorder` pair and **rejects `--call`, `--jobs` and `--deadletter`** at scaffold time. The rejection is a conditionally required template parameter `--eventhubs-streams-only-remove-call-jobs-deadletter` (its only value, `unsupported`, is not usable), so `dotnet new` fails with `Missing mandatory option(s) for the template ...: '--eventhubs-streams-only-remove-call-jobs-deadletter'` — the option name is the message. `--partitions <n>` sets `[StreamPartitions(n)]` and the partition count of the event hub in the emulator config (an event hub with exactly one partition when `--partitions` is not used, because Flowly requires the hub's partition ids to match the contract); `--stream-checkpoint sqlserver|postgres|sqlite` works as for RabbitMQ. The Receiver registers `UseAzureEventHubs("EventHubs", partitionOwnershipContainer: ...)` with the Azurite blob container `my-partition-ownership` (connection string name `PartitionOwnership`, created by the Receiver's `Program.cs` before `AddFlowly`, so a second Receiver instance shares the partitions). The event hub name is the stream queue name for `MyMessage` (`my`) and the consumer group is the handler's `ConsumerName`, which the scaffolded `MyMessageHandler` sets explicitly in `Configure` to `MyMessageHandler` (only in the Event Hubs scaffold); neither is created by Flowly, so `ehconfig.json` (`flowlyapp`) or the AppHost (`flowlyaspireapp`) declares them, and the declared consumer group must match that `ConsumerName` exactly. The `flowlyapp` `docker-compose.yml` sets `ACCEPT_EULA=Y` on the emulator, so `docker compose up -d` works without extra environment variables. In `flowlyaspireapp` the AppHost uses `Aspire.Hosting.Azure.EventHubs` (`AddAzureEventHubs("EventHubs").RunAsEmulator()`, `AddHub("my")`, `WithProperties(hub => hub.PartitionCount = n)`, `AddConsumerGroup("MyMessageHandler")`) and `Aspire.Hosting.Azure.Storage` (`AddAzureStorage("Storage").RunAsEmulator().AddBlobs("PartitionOwnership")`), both on the AppHost's Aspire version; Aspire's emulator integration sets `ACCEPT_EULA` itself. `--dashboard` scaffolds a Dashboard that registers only the Event Hubs provider (no queue submitters). `--otel`/`--otel-export` behave as for the other transports. The `flowly` and `flowlymessagelib` templates do not offer Event Hubs.

After scaffolding: `docker compose up -d` (skip for SQLite/InMemory), then `dotnet run --project Sender` / `dotnet run --project Receiver` / `dotnet run --project JobTracker` (when `--jobs`) / `dotnet run --project DeadLetterTracker` (when `--deadletter`, non-InMemory) / `dotnet run --project Dashboard` (when `--dashboard`, non-InMemory).

---

#### `flowly` — scaffold a new project

`--transport <value>` is required:

| Value | Alias | Transport |
|---|---|---|
| `rabbitmq` | `rmq` | RabbitMQ |
| `azureservicebus` | `asb` | Azure Service Bus |
| `inmemory` | `inm` | In-Memory |

Optional flags:

| Flag | Alias | Description |
|---|---|---|
| `--jobtracking` | `--jobs` | Add job state tracking. Requires `--db sqlserver|postgres|sqlite`. |
| `--deadlettertracking` | `--deadletter` | Add dead-letter tracking. Requires `--db sqlserver|postgres|sqlite`. |
| `--opentelemetry` | `--otel` | Add `Flowly.OpenTelemetry`; wires up `builder.AddFlowlyOpenTelemetry()` with no exporter. The project passes its own name (`-n`) to `AddFlowlyOpenTelemetry(serviceName)` as the default service name, so Jaeger/Zipkin show the application name; `OTEL_SERVICE_NAME` or a `service.name` entry in `OTEL_RESOURCE_ATTRIBUTES` overrides it. Without `--no-http` it also registers `AddAspNetCoreInstrumentation()` so each request is a span. |
| `--otel-export <value>` | `--oe` | Add `Flowly.OpenTelemetry` and wire an exporter. Values: `default` (OTLP gated on env var), `jaeger` (OTLP unconditional, sets `OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317` in launchSettings), `zipkin` (Zipkin). Implies `--otel`. |
| `--inline` | | Wire Flowly inline in Program.cs instead of a config class |
| `--no-http` | | Configure as a worker service with no HTTP listener; uses `Host.CreateApplicationBuilder` instead of `WebApplication.CreateBuilder` |

```bash
# Minimal RabbitMQ receiver
dotnet new flowly --transport rabbitmq -o Receiver

# Full-featured ASB processor (class-based)
dotnet new flowly --transport asb --jobs --db sqlserver --deadletter --otel -o Processor

# RabbitMQ receiver with Jaeger export
dotnet new flowly --transport rabbitmq --otel-export jaeger -o Receiver
```

**Generated files:** `<ProjectName>.csproj`, `Program.cs`, `FlowlyConfiguration.cs` (omitted with `--inline`), `appsettings.json`, `appsettings.Development.json` with dev connection strings.

#### `flowlymessagelib` — scaffold a message contracts library

Creates a class library pre-wired with Flowly for holding shared message contracts. Reference this from both sender and receiver services.

```bash
dotnet new flowlymessagelib -o <ProjectName>
```

| Flag | Alias | Description |
|---|---|---|
| `--jobtracking` | `--jobs` | Add `Flowly.Jobs` dependency and a `MyJobMessage.cs` starter file |

**Generated files:** `<ProjectName>.csproj` (references `Flowly`; also `Flowly.Jobs` with `--jobs`), `MyMessage.cs`, `MyJobMessage.cs` (only with `--jobs`). All files use the project name as the top-level namespace.

#### `flowlyskills` — install AI agent skills (Claude Code or GitHub Copilot CLI)

Drops Flowly AI skills into the current directory. Run from the repo root.

```bash
dotnet new flowlyskills                      # Claude Code (default) -> .claude/skills/
dotnet new flowlyskills --agent copilot      # GitHub Copilot CLI    -> .github/skills/
```

| Option | Values | Default | Description |
|---|---|---|---|
| `--agent` | `claude`, `copilot` | `claude` | Target agent. Only the destination folder differs; the skill files are identical. GitHub Copilot CLI also reads `.claude/skills/`, so the default install works with both tools. |

Teaches the agent to scaffold message handlers, recurring jobs, contracts assemblies, and configure transports.

The template pack lives in `src/Flowly.Templates/`. Template content is in `src/Flowly.Templates/content/`. The `SyncSkills` MSBuild target copies the live `.claude/skills/` into `content/flowly-skills/.claude/skills/` at build time; the template's `agent` choice parameter renames that folder to `.github/skills/` for `--agent copilot` (a conditional `rename` in the `sources` modifiers of its `template.json`).

---

### 13. Local Development Setup

The `Samples/AzureServiceBus/Aspire/` folder contains a reference Aspire implementation.

#### Aspire AppHost integration (`Flowly.AzureServiceBus.Aspire`)

The `Flowly.AzureServiceBus.Aspire` NuGet package provides AppHost extension methods that automatically discover and register queues from service projects. Reference it from the AppHost with `IsAspireProjectResource="false"`:

```xml
<ProjectReference Include="..." IsAspireProjectResource="false" />
```

> **Important:** Every service project that calls `AddFlowly` in its AppHost must use the class-based configuration pattern — a class that inherits `Configuration`. Inline `AddFlowly(options, configure => ...)` configurations are not supported; `AddFlowly` on the AppHost side discovers topology by scanning the project assembly via reflection, and a lambda has no discoverable identity. Attempting to call `azureServiceBus.AddFlowly(project)` for a project without a `Configuration` subclass (a.k.a. `Flowly.Configuration`) throws `InvalidOperationException` at AppHost startup.

Usage in `Program.cs`:

```csharp
using Flowly.AzureServiceBus.Aspire;

var azureServiceBus = builder.AddAzureServiceBus("EmulatorNamespace").RunAsEmulator(...);

var backendProcessor = builder.AddProject<Projects.BackendProcessor>("BackendProcessor");
azureServiceBus.AddFlowly(backendProcessor);  // discovers queues and events via FlowlyConfiguration

backendProcessor
    .WithReference(azureServiceBus)
    .WaitFor(azureServiceBus);
```

`AddFlowly(project)` loads the project assembly via an isolated `AssemblyLoadContext`, finds the `Configuration` subclass (a.k.a. `Flowly.Configuration`), and collects `DeferredQueueRegistration` and `DeferredEventRegistration` instances automatically. Queue properties (lock duration, TTL, dead-lettering, session) are set on the Service Bus queue and topic resources via `WithProperties`. The time to live is the configured value (1 day by default); only when the Service Bus resource runs as the emulator (`RunAsEmulator`) is it capped at 1 hour, the emulator's maximum, by a `BeforeStartEvent` subscription, so `RunAsEmulator` may come before or after `AddFlowly`.

**RPC call handlers:** When a sender uses `AddCallSubmitter<TMessage>()`, it owns a reply queue per call queue, named `{callQueue}-reply-{InstanceName}` with the default kebab-case resolver. The emulator must have these queues pre-created. Call `AddFlowly` for the sender project too. The instance name is read from the `InstanceName` override on the sender's configuration class (`FlowlyDesignTimeFactory.InstanceName`), which `AddFlowly<TConfiguration>()` also uses at runtime (unless the options delegate sets `FlowlyOptions.InstanceName`, which then wins at runtime but is not seen by the AppHost, so the reply queues would not match):

```csharp
azureServiceBus.AddFlowly(receiver);   // main queue
azureServiceBus.AddFlowly(sender);     // reply queues
```

Without that override, topology discovery runs with no `InstanceName` context and `AddCallSubmitter` throws `InvalidOperationException: FlowlyOptions.InstanceName must be set` at AppHost startup. There is no explicit topology overload: a project without a `Configuration` subclass is not supported.

For plain Docker Compose, use `Flowly.Tool` to generate `emulator-config.json` for the Azure Service Bus emulator container.

---

### 13.1 Transport Internals (Azure Service Bus)

| Feature | Implementation |
|---|---|
| Regular handler | `ServiceBusProcessor` with PeekLock, `AutoCompleteMessages = false` |
| Batch handler | `ServiceBusReceiver` in manual receive/complete loop |
| Recurring job handler | `ServiceBusSessionProcessor` (session = job type name) |
| Serialization | `System.Text.Json` |
| Lock renewal | Automatic for up to 6 hours |
| Retry republish | Re-publish to same queue with `ScheduledEnqueueTime` + `flowly-retry-count` app property |
| Custom message properties | Written to and read from `ApplicationProperties` (string values) |
| Dead letter (retry exhausted) | `ProcessMessageEventArgs.DeadLetterMessageAsync` |
| Dead letter sub-queue read | `ServiceBusReceiver` with `SubQueue.DeadLetter` |

`AutoCompleteMessages = false` is set on all processors. Settlement (`Complete` / `DeadLetter`) is handled explicitly by the processing background services (`MessageProcessingBackgroundService` for message, call and job handlers) after the handler returns or after retry/failure decisions are made.

---

### 14. Transport Internals (InMemory)

| Feature | Implementation |
|---|---|
| Regular handler | `InMemoryMessageBusProcessor<T>` reading from a bounded `Channel<InMemoryEnvelope>` |
| Batch handler | `InMemoryMessageBusReceiver` pulling from the same channel with timeout |
| Recurring job handler | `InMemoryExecutionLaneProcessor` reading from a per-session `Channel<InMemoryEnvelope>` |
| Serialization | `System.Text.Json` |
| Scheduled delivery (retry delay) | `InMemoryScheduler` hosted service; drains a `PriorityQueue` every 100 ms |
| Dead letter | `InMemoryReceivedMessage.DeadLetter()` writes to a separate DLQ `Channel<InMemoryEnvelope>` |
| Event fan-out | `InMemoryMessageBusSender` (SenderMode.Topic) writes to every registered subscription channel |
| Targeted event requeue | `InMemoryMessageBusSender` (SenderMode.TopicRetry) reads `flowly-target-subscription` from app properties and routes to one subscription |
| Stream handler | `InMemoryStreamProcessor<T>` polling `InMemoryStreamLog` from its own cursor; in-process retry on the batch, no requeue; holds the failed batch and halts consumption once retries are exhausted, the reader loop simply awaiting the runner's bounded buffer (same contract as RabbitMQ's stream handler, different storage) |

Each `InMemoryBroker` instance (one per provider name) lazily creates queue channels on first access, while `InMemoryTopologyCreator.CreateEventTopology` pre-creates event subscription channels during `QueueRegistrarHostedService.StartAsync` (`createTopologyOverride: true`) so events raised immediately after host startup are buffered before `EventHandlerBackgroundService` starts consuming. No external broker connection is needed.

Registration: `.UseInMemory()`. Optionally configure via `Action<InMemoryOptions>`:
- `MaxMessageSizeBytes` (default 1 MB) — throws `MessageTooLargeException` when exceeded; not enforced when `EnableReferencePassing` is `true`.
- `ChannelCapacity` (default 1000) — bounded channel capacity; writers block when full.
- `EnableReferencePassing` (default `false`) — when `true`, messages bypass JSON serialisation: the sender stores the original object reference in the envelope (`InMemoryEnvelope.OriginalMessage`) and the receiver returns it directly via `is TMessage` pattern match. Useful as a mediator-style starting point before migrating to a real broker. Retries and scheduled delivery preserve the reference. Serialisation fidelity is not tested in this mode. For stream queues, also disables `MaxLengthBytes` retention (see below).

#### Stream storage — `InMemoryStreamLog`

`InMemoryBroker` holds one `InMemoryStreamLog` per stream queue name (`GetOrCreateStreamLog`), separate from the classic per-queue `Channel<InMemoryEnvelope>`. It's an append-only `List<InMemoryEnvelope>` behind a lock, addressed by a monotonically increasing offset (a running counter, not the list index — retention trimming shifts the list without renumbering surviving entries). `InMemoryMessageBusSender` routes a send/record to the log instead of the classic channel via `InMemoryBroker.EnqueueOrAppend`, which checks `IsStreamQueue(queueName)` against `StreamQueueManifest` (see below). Readers (`InMemoryStreamProcessor<T>`, one per `MessageStreamHandler` registration) each hold their own cursor and call `ReadFrom(offset)` — a non-destructive read, unlike the classic channel path — then wait on a broadcast `TaskCompletionSource` signal when caught up, so multiple readers can each replay the full log independently without stealing entries from one another.

`StreamQueueManifest` (populated by `AddMessageStreamHandler`/`AddMessageRecorder`) is resolved once via `StreamQueueManifest.GetOrCreate(services)` inside `UseInMemory()` — mirroring exactly how `UseRabbitMq()` resolves it — and passed into `InMemoryBroker`'s constructor. `AddMessageStreamHandler`/`AddMessageRecorder` must still be called after `UseInMemory()` (the same requirement as every other handler/submitter registration — `ProviderNameResolver` needs a transport already registered), but within that order it doesn't matter that `UseInMemory()` constructs the broker/manifest before any queue has been marked as a stream: `GetOrCreate` returns the same singleton instance, so the later `MarkAsStream` call from the stream registration mutates the exact manifest the broker is already holding a reference to.

---

### 15. Transport Internals (RabbitMQ)

| Feature | Implementation |
|---|---|
| Regular handler | `AsyncEventingBasicConsumer` (push-based), manual ack |
| Batch handler | `BasicGetAsync` polling loop |
| Recurring job handler | Execution lane queue per job type |
| Serialization | `System.Text.Json` |
| Retry republish | Re-publish to `{queue}.retry` with per-message TTL (`x-expiration`); DLX routes back to main queue on expiry |
| Custom message properties | Written as headers and read back from string / UTF-8 bytes headers, excluding `x-first-death-*` and `x-last-death-*`; streams read them from the AMQP application properties |
| Dead letter | `BasicNackAsync(requeue: false)` routes to `{queue}.dead-letter` via DLX exchange `{queue}.dlx` |
| Connection pooling | Separate publisher and consumer connections (`IRabbitMqConnectionPool`) |
| Stream handler | `AsyncEventingBasicConsumer` with `x-stream-offset` consume argument (`"first"`/`"next"`/numeric offset/`AmqpTimestamp`, where `StartPosition.Last()` is resolved once at start to the numeric offset of the next message, falling back to `"next"`, and so delivers only messages published after attach); in-process retry on the batch, no requeue; holds the failed batch (no ack, no skip) once retries are exhausted; the AMQP delivery handler awaits the runner's bounded buffer and the unacknowledged prefetch window stops the broker delivering; the channel (and every channel the recovery reopens) uses a consumer dispatch concurrency of 1 while prefetch is `MaxMessagesBeforeProcessing`, and the processor's handler limit is 1 for a stream, so deliveries reach the buffer one at a time in `x-stream-offset` order on a channel and across a channel the broker closes and Flowly reopens, and a batch's checkpoint does not pass an offset that lands in the next batch |

#### Consumer channel recovery — channel closed or consumer cancelled by the broker

What the broker does when a handler holds a delivery longer than its acknowledgement timeout (`consumer_timeout`) was observed to depend on the broker version and the queue type: (1) RabbitMQ 3.13.7, classic queue with `x-consumer-timeout`: the broker closed the channel at the timeout, the delivery's cancellation token was cancelled and the handler kept running; (2) RabbitMQ 4.4.1, classic queue with the `consumer-timeout` policy: in a 164 second window the consumer stayed registered and the message stayed unacknowledged, nothing happened (the timeout was not enforced in that window); (3) RabbitMQ 4.4.1, quorum queue with the same policy: between 62 and 82 seconds the broker cancelled the consumer (consumer count zero, message back to ready), the channel stayed open and the token was not observed to be cancelled; with prefetch 3 the cancel returned only the delivery past the timeout, the deliveries it left on the channel could still be acknowledged there, and when they exceeded the timeout in turn the broker closed the channel with `406 PRECONDITION_FAILED` as in (1), cancelling every token on it. Anything else (other versions and queue types, a 4.4 classic queue beyond 164 seconds) was not observed; keep every statement about the timeout to these results. The live runs behind this section (versions, timings, consumer counts) are recorded in `docs/ai/rabbitmq-consumer-recovery-verification.md`. `RabbitMqConsumerChannelRecovery` (`Flowly.RabbitMQ`) is used by the queue (`RabbitMqMessageBusProcessor`), event (`RabbitMqEventProcessor`) and execution lane (`RabbitMqExecutionLaneProcessor`) consumers: it subscribes to `IChannel.ChannelShutdownAsync` and ignores a close by the application or with reply code 200. When the consumer connection is still open (`RabbitMqChannelRecoverySettings.IsConnectionOpen`) it logs the reply code and text as an error and starts one recovery loop (an interlocked flag): it first discards the closed channel under the gate (unsubscribes its shutdown handler, clears the channel and the consumer tag, closes it while tolerating `OperationInterruptedException`, logged at debug, and disposes it in a `finally`, so the channel is disposed also when closing it fails for another reason; any other failure is logged as a warning and the recovery goes on; observed against RabbitMQ 3.13.7 with RabbitMQ.Client 7.2.2, closing a broker-closed channel, like the client's own connection shutdown, waits until the consumer callback of its in-flight delivery returns, so with a handler that ignores its cancelled token the discard, and with it the resume, completes only when that handler returns (a `Stop` or `DisposeAsync` does not wait for it, see below), 80 seconds in the test with one handler at a time; with four concurrent handlers on RabbitMQ 3.13.7 it waited for every handler still running on the old channel, resuming 90 seconds after the close when the last of two token-ignoring handlers returned, and the same held on RabbitMQ 4.4.1 for a channel closed after a quorum cancel), so the client no longer records that channel or its consumer and its automatic connection recovery cannot restore it next to the replacement (two consumers would let a prefetch-1 execution lane run two messages at once, and the broker would redeliver the old channel's unacknowledged messages while their first executions still run). Observed against RabbitMQ 3.13.7: a broker-closed channel the application had not closed was restored by the client's connection recovery with its original consumer tag and received the redelivered message; with the discard, a connection dropped while the recovery waited and a second drop after it had resumed each left exactly one consumer on the queue. Re-run with the connection dropped 10 seconds after the close while the handler still ran: the client reported the connection shutdown only when that handler returned, 20 seconds later, its recovery restored no consumer, and Flowly resumed 5 seconds after the connection was back (one consumer). The quorum queue cancellation of observation (3) arrives as a `basic.cancel`. The recovery creates each consumer itself (`RabbitMqBrokerCancellableConsumer`, an `AsyncEventingBasicConsumer` that the processors' `startConsuming` callback receives together with the channel) and overrides `HandleBasicCancelAsync`, the client's notification of a broker `basic.cancel`: `AsyncEventingBasicConsumer.UnregisteredAsync` is not usable for this because RabbitMQ.Client 7.2.2 raises it for a broker cancel, for the cancel-ok of Flowly's own `basic.cancel` and for a channel shutdown alike (checked by compiling a probe against the package). A broker cancellation of the current consumer (a stale consumer of a replaced channel is ignored, so a second consumer is never added to a channel) logs the consumer tag as an error (`basic.cancel` carries no reason, so the message says the broker cancelled the consumer and names the acknowledgement timeout on a quorum queue only as one possible cause) and starts the same single recovery loop under the same lock and stopped check as a channel shutdown, so a cancellation during `Stop` or `DisposeAsync` starts nothing and logs nothing. The callback runs once per consumer: a repeated `basic.cancel` for the same consumer only runs the client's own cancellation handling, and only `HandleBasicCancelAsync` invokes it, never the cancel-ok of Flowly's own `basic.cancel` or a channel shutdown (unit-tested on the real `AsyncEventingBasicConsumer` base). Only the error that starts a recovery names the acknowledgement timeout, as one possible cause: a broker close or cancel that arrives while the recovery loop runs (the interlocked flag is set, for example when consume is refused on a deleted queue and the broker closes the new channel with `404 NOT_FOUND`) is logged as an error with only the reply code and text, or the consumer tag, and the failed attempt itself as a warning that it is retried. Each attempt runs under the gate and always discards the current channel, if there is one, as described above (still open after a broker cancel, closed after a broker close; closing tolerates a channel that is already closed), then opens a new one. A broker cancel never resumes on the same channel: the client keeps the cancelled consumer recorded on its channel until the channel is closed, so its automatic connection recovery would re-register it next to the new consumer (doubled prefetch, and after `StopProcessing` the stale consumer would keep delivering until disposal), and a late acknowledgement would go to a channel the broker has already moved past. A failed consume discards the channel it was tried on, so the next attempt opens yet another channel. After clearing the flag the loop also checks whether the current consumer was cancelled by the broker in the meantime and recovers again, like a channel closed during the recovery. The RabbitMQ client dispatches `basic.cancel` through the consumer's work queue with the deliveries (`WorkType.Cancel`), so with one handler at a time the notification, and the resume, wait for the running handler to return (observed on RabbitMQ 4.4.1: the queue had no consumer for about 40 seconds while the returned message was ready; with three concurrent handlers that were all busy the notification waited for the first of them to return, and the replacement for the last); the channel stays open and the delivery's token was not observed to be cancelled (observation 3). A late acknowledgement of the returned delivery never closed the channel or settled the message on RabbitMQ 4.4.1: sent 25 or 50 seconds after the cancel it was ignored and the message stayed ready; sent 5 to 9 seconds after it, the message left the ready state until the channel was closed and was then ready again (`x-acquired-count` 2), so closing the old channel, which the replacement always does, loses nothing and the message is redelivered. Re-run against RabbitMQ 4.4.1 with the cancellation handling and the channel replacement: a connection dropped after the resume left one consumer on the replacement channel (the client restored only that consumer); a connection dropped while the cancel was still queued behind the running handler made the client restore the cancelled consumer under its original tag, which the broker accepted, and once the handler returned the queued cancel made Flowly replace that channel, again leaving one consumer. A cancel that the broker sent while the client could not receive it (connection cut afterwards) never reached the client: nothing was kept or acted on, Flowly's recovery did not run, and the client's connection recovery restored the consumer under its original tag (one consumer). In both cases, and with `MaxConcurrentCalls` 1, the redelivered message was handled on the restored consumer while the first execution, which ignored its token, still ran, as long as only prefetch and dispatch concurrency limited the processor; the processor-wide handler limit makes such a redelivery wait for the first execution (see "Handler concurrency across connection recovery" below). The unit tests of the cancellation handling use fake channels, whose fixture models the client's consumer recording (a channel's recorded consumers are removed when it is closed or disposed, not by a broker cancel). The recovery re-opens a channel through `RabbitMqChannelRecoverySettings.ReopenChannel` (consumer connection, same dispatch concurrency), subscribes to the new channel's shutdown before re-running qos and consume, and sets the new channel and consumer tag. A failed attempt waits the current retry delay, which starts at `RetryDelay` (5 seconds), doubles after each failed attempt and is capped at `MaxRetryDelay` (5 minutes), so a deleted queue is retried, and logged as an error and a warning, at most once every 5 minutes; the retry never gives up and no health check reports it. The delay restarts at `RetryDelay` when a recovery begins more than `RecentResumeWindow` after the last successful resume, and after an attempt that found the connection closed. When `ReopenChannel` finds the connection closed (it returns `null`), the recovery does not end: it logs one warning per outage (neutral, without the timeout hint; an attempt that fails with an exception ends the outage, so the next closed connection is warned about again) and keeps retrying every `RetryDelay` (not doubled, so consuming resumes soon after the connection is back) until the connection is open again and consuming has resumed, or the processor is stopped, so a channel the broker closed never depends on the client's automatic recovery restoring it. After clearing the flag the loop checks whether the new channel was closed in the meantime (a close that arrived while the flag was still set) and recovers again (discarding that channel first), so a second close is never lost. A recovery that starts within `RabbitMqChannelRecoverySettings.RecentResumeWindow` (60 seconds) of the last successful resume, whether from that re-check or from a new close or cancel after the loop ended, first logs a warning and waits the current retry delay (`RetryDelay`, 5 seconds, at first, doubled after each such wait up to `MaxRetryDelay`) on the settings' `TimeProvider`, cancelled by the stopped token so `Stop` and `DisposeAsync` still return promptly; a broker that closes every new channel as soon as it consumes therefore gets attempts at a growing interval instead of a tight open, consume and close loop, while the first recovery after a longer healthy period starts at once. When the connection is not open the shutdown is a connection loss: it is logged as a warning without the timeout hint and the client's own automatic recovery restores the consumer, so nothing is created (a second consumer would duplicate it). A `SemaphoreSlim` guards the channel, the consumer tag and the stopped check: `Stop` and `DisposeAsync` cancel the recovery token, await the running recovery and then take the gate. The discard awaits the release of the old channel with the recovery token, so once a stop cancels it the recovery ends at once with a warning while the release goes on in the background: it closes and disposes that old channel exactly once when its handlers return, logs a failure as a warning and never touches the replacement or any other state, and the recovery opens no new channel after the stop. `Stop` awaits the recovery, the gate and the `basic.cancel` with its own token: when that token fires (a host shutdown timeout) it logs a warning and returns without throwing, and `DisposeAsync` later cancels the consumer and closes the channel; and a recovery that loses the race (stopped while re-opening or while consume is on the wire) closes the channel it opened, so after `StopProcessing` no consumer of the processor remains. The stopped check and the start of a recovery in the shutdown handler are one step under a lock that `Stop` and `DisposeAsync` take after cancelling and before awaiting the running recovery, so a shutdown that arrives during stop or disposal starts no recovery and logs nothing; a recovery step that runs after the stop does not touch a channel (a broker-closed channel it did not discard yet is released by `DisposeAsync`), and `DisposeAsync` clears `Channel` after disposing it. While the connection is down after the discard there is no current channel: `StopProcessing` and `DisposeAsync` then do not touch the discarded channel (no `basic.cancel`, close or dispose on it). `StopProcessing` skips the cancel on a closed channel and tolerates `OperationInterruptedException` (which includes `AlreadyClosedException`) during `basic.cancel`, logged at debug; other exceptions propagate. The logger comes from `RabbitMqClientLoggerBinding`, a hosted service that sets `RabbitMqMessageBusClient.Logger`. The non-partitioned stream consumer (`CreateStreamProcessor`) is a `RabbitMqMessageBusProcessor` with recovery settings and a `RabbitMqStreamResumeOffset`, which supplies the consume arguments for every (re)consume: the configured start position until a delivery carrying `x-stream-offset` has been handed over (all `ProcessMessage` handlers returned, which for a stream means written into the runner's batch buffer), then the highest handed-over offset plus one, or the lowest offset whose hand-over threw (the delivery token is cancelled when the channel closes, so a buffer write blocked by backpressure is interrupted) when that is lower. Each computation becomes the baseline of the next, so a second close before any new delivery resumes at the same offset. Everything handed over is already in the runner's buffer or held batch and is processed from there, so the resume neither skips nor replays; the checkpoint is not consulted because it lags the buffer and would replay batches still being processed. When nothing was handed over before the close, the original start position is used again (with a checkpoint this is already `Offset(stored + 1)`; `Last` attaches at `next` again and does not deliver what was published during the outage). Stream deliveries are created with `isStreamDelivery`: `RabbitMqReceivedMessage.Complete` skips the acknowledgement when the delivery's channel is closed and ignores an `AlreadyClosedException`, because on a stream an acknowledgement only returns consumer credit and the position is held by the resume offset, so a buffered batch from the replaced channel does not halt the runner with an acknowledgement failure; queue deliveries still throw. Partitioned streams (Super Streams over the Stream protocol client) are not part of this recovery. The batch receiver (`RabbitMqMessageBusReceiver`, `CreateReceiver`) uses the same `RabbitMqConsumerChannelRecovery` with recovery settings for dispatch concurrency 1: its first `ReceiveMessages` call starts the consumer through `Start`, with the prefetch taken from that call's batch size, and every resume re-runs the same qos and consume on the new channel. Each buffered delivery carries the channel it arrived on and the delivery's cancellation token (`BasicDeliverEventArgs.CancellationToken`, the token of the client's consumer dispatcher for that channel incarnation, cancelled by RabbitMQ.Client 7.2 when the channel shuts down for any reason, before the shutdown is reported; a channel restored by connection recovery gets a new dispatcher and a fresh token); `ReceiveMessages` drops a buffered delivery whose channel is closed or whose token is cancelled (one warning per call with the count) because the broker requeues every unacknowledged delivery of a closed channel and delivers it again, and `RabbitMqBatchReceivedMessage` acknowledges on its own channel, skipping the acknowledgement when that channel is closed and ignoring an `AlreadyClosedException` (`TryComplete`; `CompleteMessages` logs one warning with the number skipped). A batch already handed to the handler is therefore delivered again and handled twice (batch handlers must be idempotent), including the at-most-once window between the acknowledgement and the handler and a failed batch whose retry copies were republished before the skipped acknowledgement. The receiver's consumer callback only writes to the buffer, so releasing the closed channel never waits for a batch handler. Observed against RabbitMQ 3.13.7 (classic queue, `x-consumer-timeout` 5000 ms, batch size 3): a batch held unacknowledged was closed by the broker at 60 s, consuming resumed at once on a new channel, the later acknowledgement was skipped with the warning and the three messages came back as the next batch; with the batch acknowledged first and three further deliveries buffered during a long handler, the broker closed the channel for the buffered ones, they were dropped with the warning and delivered again; one consumer and no ready messages afterwards in both runs. A lost connection raises `ChannelShutdownAsync` too, but the client's automatic recovery restores the consumer on the same channel object, which then no longer reports itself closed; the cancelled token is what drops the deliveries buffered before the drop, including one the old dispatcher still handed to the consumer after the shutdown began (their acknowledgement would be discarded by the client after the recovery and the broker delivers them again). Deliveries of the restored consumer carry the fresh token and are kept. Observed against RabbitMQ 3.13.7 (batch size 3, connection closed while three deliveries were buffered): without the check the three were handed out from the buffer and again after redelivery; with it they were handled once. There is no per-queue `x-consumer-timeout` option: the limit is documented as a broker setting and handlers must expect redelivery. The delivery's cancellation token is cancelled by the RabbitMQ client when its channel closes (observation 1), which also ends the alive signal of a running job attempt (it is linked to that token); a redelivered message starts the job again. After a lost connection the stream consumer is also resumed by Flowly rather than by the RabbitMQ client's automatic recovery (which would re-issue the original `x-stream-offset`): once the connection has been recovered it continues at the same offset as after a channel close.

#### Handler concurrency across connection recovery

The queue, event subscription and execution lane processors (`RabbitMqMessageBusProcessor`, `RabbitMqEventProcessor`, `RabbitMqExecutionLaneProcessor`) each hold a `RabbitMqHandlerConcurrencyLimit` (a semaphore sized `MaxConcurrentCalls`, at least 1; the non-partitioned stream processor holds one sized 1, so its hand-overs stay in offset order) that every delivery enters before its handlers run and leaves after they have finished (on a `PeekLock` lane, after the acknowledgement). Prefetch and the channel's dispatch concurrency only limit one channel incarnation: after a lost connection the RabbitMQ client's automatic recovery restores the consumer on a new inner channel and the broker redelivers the unacknowledged messages while the first executions, whose delivery token the client cancelled, may still run (observed on RabbitMQ 4.4.1 with one handler at a time before this limit existed: the redelivery was handled seconds before the first handler returned). The limit lives on the processor, so it spans channel replacements and connection recoveries: a redelivery waits for a free slot. Execution lanes consume with `ReceiveAndDelete`, so the broker does not redeliver a lane trigger; there the limit makes the next trigger delivered on the restored consumer wait for the run still going, so one process never runs a recurring job twice in parallel. A delivery whose token is cancelled while it waits is not handled (its channel is gone, so the broker delivers it again; a non-partitioned stream delivery is recorded as not handed over, so the resume offset includes it); with `ReceiveAndDelete` the wait ignores the delivery token, because the broker has already removed the message. `StopProcessing` and `DisposeAsync` end every wait first, so a stopping processor never waits for, or starts, a handler behind one that ignores its token; a `ReceiveAndDelete` delivery waiting at that moment (for example a lane trigger) is dropped. The limit is covered by unit tests with fake channels; the connection-drop run against a live broker has not been repeated with it. The partitioned stream consumer (Stream protocol) and the batch receiver are not covered.

#### Stream queue topology — no DLX, no retry queue

`StreamQueueManifest` (populated by `AddMessageStreamHandler`/`AddMessageRecorder`) tells `RabbitMqMessagingTopologyCreator` and `RabbitMqRetryTopologyValidator` which queue names are streams, keyed by queue name — `Flowly.InMemory` reads the same manifest (via `InMemoryBroker.IsStreamQueue`/`GetOrCreateStreamLog`) to route sends to `InMemoryStreamLog` instead of the classic channel. Kept as a transport-side side-channel rather than a field on the shared, transport-agnostic `DeferredQueueRegistration` record — that record is also consumed by `Flowly.AzureServiceBus.Aspire`, which has no concept of stream queues.

For a stream queue, `DeclareQueueTopology` short-circuits (like the `IReplyQueueDescription` branch, which declares a missing call reply queue without arguments) and declares only the queue itself with `x-queue-type: stream` plus `x-max-age`/`x-max-length-bytes` when set via `[StreamRetention]` — no `.dlx` exchange, no `.dead-letter` queue, no `.retry` queue. `RabbitMqRetryTopologyValidator` correspondingly skips `.retry`-queue validation for any queue the manifest marks as a stream.

#### Retry queue topology — DLX constraint

The retry delay mechanism depends on a pre-configured Dead Letter Exchange. `RabbitMqMessagingTopologyCreator` declares the following for each queue when `createTopology: true` (the default):

- `{queue}.retry` — durable, with `x-dead-letter-exchange: ""` and `x-dead-letter-routing-key: {queue}`
- `{queue}.dlx` — direct exchange for dead-lettering exhausted messages
- `{queue}.dead-letter` — durable queue bound to `{queue}.dlx`

Call reply queues (`IReplyQueueDescription`) and streams get none of these. When `createTopology: false`, the retry queue must be pre-declared with those exact arguments. **Flowly validates this at startup** (reply queues and streams are skipped): if `{queue}.retry` does not exist, startup fails with `InvalidOperationException` that names the missing queue and lists the required arguments.

The validator uses `QueueDeclarePassiveAsync` to confirm existence. It cannot verify that the DLX arguments are set correctly — if the queue exists but was declared without `x-dead-letter-exchange`, retried messages will expire silently without re-routing. Always declare the retry queue with the exact arguments above.

#### Partitioned stream topology — declared vs. actual partition count

A partition count on the broker that differs from the `[StreamPartitions(n)]` count declared on the message contract fails host startup with an `InvalidOperationException` naming the stream, the declared count and the broker's count, in both `createTopology` modes. `RabbitMqPartitionedStreamCountVerifier` (`Flowly.RabbitMQ/RabbitMqPartitionedStreamCountVerifier.cs`) holds the one comparison and the one message: it queries the broker's actual Super Stream partitions via `IRabbitMqConnectionPool.QueryStreamPartitions` (which wraps the RabbitMQ Stream protocol client's `StreamSystem.QueryPartition`, so it needs the stream port) and throws when the count differs — a mismatch would otherwise let `RabbitMqMessageBusSender.ResolvePartition` compute routing keys with no matching exchange binding (publishes silently dropped) or leave real broker partitions permanently unconsumed.

- `createTopology: false`: `RabbitMqPartitionedStreamTopologyValidator` (`Flowly.RabbitMQ/RabbitMqPartitionedStreamTopologyValidator.cs`) is a second `IMessagingTopologyValidator` registered alongside `RabbitMqRetryTopologyValidator` — `QueueRegistrarHostedService` runs every validator whose `ProviderName` matches the provider, not just the first match, so both compose. It runs the verifier for every queue `StreamQueueManifest.GetPartitionCount` reports as partitioned, and additionally turns a missing Super Stream into an `InvalidOperationException` that explains the pre-provisioning requirement.
- `createTopology: true`: `RabbitMqMessagingTopologyCreator` runs the same verifier right after its additive declaration of the partitioned queue (core `QueueRegistrarHostedService` runs validators only when topology creation is off, so the check lives in the RabbitMQ topology creator and core is unchanged). Missing partition streams and bindings are created first, so fewer partitions on the broker than declared are topped up and pass; more partitions than declared fail.

Flowly never deletes or re-creates partition streams or bindings to make the broker match the contract; resolving drift is an operator action on the broker. Changing the partition count of a live stream is not supported and is treated as drift. Because the check uses the Stream protocol, a sender-only host with `createTopology: true` also needs the stream port reachable at startup.

A Super Stream created outside Flowly (for example with `rabbitmq-streams add_super_stream`) is used with `createTopology: false`. `RabbitMqMessagingTopologyCreator`'s AMQP declaration is not compatible with such a Super Stream — the broker rejects it with `PRECONDITION_FAILED - inequivalent arg 'x-queue-leader-locator'`, before the partition count is compared — and it is deliberately not made compatible. With `createTopology: false` the Super Stream is consumed and published to unchanged and `RabbitMqPartitionedStreamTopologyValidator` still compares the partition count.

#### Partitioned stream consumer — recovery of a partition whose start position cannot be resolved

`RabbitMqPartitionedStreamConsumer<TMessage>` (`Flowly.RabbitMQ`, behind the unchanged `IPartitionedStreamConsumer<TMessage>` contract; the shared service only observes the states) keeps the reliable `Consumer` of `RabbitMQ.Stream.Client` and recovers a `Waiting` partition without a process restart. The time constants are internal (`RabbitMqPartitionedStreamTimings`), not options.

- **Bounded retry in the listener.** The `ConsumerUpdateListener` callback retries the `resolveStartPosition` delegate (checkpoint store, seed resolver) with a doubling delay (0.5 s up to 5 s) until a 40 second window, measured from the start of the callback (so a wait for an earlier revocation of the same partition counts), has passed; the window is kept under the 60 seconds after which the broker closes a connection whose listener callback has not returned. The connection of that partition delivers nothing while the callback waits (one consumer per connection, so other partitions are unaffected) and nothing is dropped. A shutdown or recreation cancels the callback. `RabbitMqPartitionedStreamConsumer` implements `IStartPositionRetryingConsumer` and raises `StartPositionResolutionExhausted` (partition, last failure) only when the window ends, which is when the shared service records `Waiting`; a failed attempt that a later one absorbs records nothing, so a short outage never shows as `Waiting` (and never makes the health check unhealthy) and the partition goes straight to `Running`. Event Hubs and InMemory have no retry window and keep recording `Waiting` from every failed start position.
- **Fallback at the end of the window.** The last failure is logged and rethrown, as before: the client attaches the partition at `next`, no processor or loop exists, nothing is checkpointed. What the client delivers for it is dropped by `RabbitMqStreamPartitionDropSummary`: every drop increments `flowly.message.stream.partition.dropped` (tags `messaging.destination.name`, `consumer`, `partition`; created by the transport on the `Flowly` meter because transports have no `IHandlerInstrumentation`), and the log gets one warning per partition at most every 30 seconds with the count and the last start position error (the first drop is logged right away; the leftover count is logged when the partition starts). Nothing is skipped: the dropped messages are delivered again from the stored position.
- **Automatic recreation.** A partition that fails marks itself in the current consumer generation and triggers `RabbitMqWaitingPartitionRecovery`, a single loop per consumer: after a growing delay (5 s doubling up to 2 min) it closes the Stream consumer, waits for its callbacks, stops every live processing loop (`PartitionRevoked`) and creates the consumer again, so the broker offers every partition once more and the listener resolves them anew. A recreation never overlaps another, ends when the partitions have all resolved (checked after the delay and again after a 2 second settle time following a recreation) or the consumer stops, and survives a failing `Consumer.Create` (it is tried again after the next delay). Each consumer incarnation is a generation: once cancelled, its message and listener callbacks do nothing, so a late callback cannot register a loop or count as a drop, and the reliable client's own reconnect handling stops with `Close()`. A waiting partition that does not come back after a recreation (it moved to another instance) is released with `PartitionRevoked` so no waiting entry stays behind.
- **Stand-down.** A recreation that created the consumer and after which a partition is still waiting (after the settle time and the callbacks still running, each bounded by the 40 second window) is a failed recreation; a recreation whose `Consumer.Create` failed is not counted. After 3 consecutive failed recreations (`StandDownAfterFailedRecreations`, per consumer, not per partition) the recovery calls `CloseForStandDown`, which closes the consumer exactly like a recreation does (live loops stopped and revoked, callbacks awaited, consumer closed), keeps it closed for a cool-down (`StandDownInitial` 1 minute, doubling with each successive stand-down up to `StandDownMax` 5 minutes) and then recreates it unconditionally, so a lone instance still recovers and the cool-down only delays. The failed count restarts at zero after each stand-down; the count, the recreation back-off and the cool-down escalation reset when no partition is waiting any more. A stop during the cool-down cancels it and no recreation follows. It logs one warning ("Standing down the partitioned consumer of stream queue ...") and increments `flowly.message.stream.partition.stand_downs` (tags `messaging.destination.name`, `consumer`; created by `RabbitMqWaitingPartitionRecovery` on the `Flowly` meter). The `Waiting` state model is unchanged (the entry stays through the cool-down); halted partitions never start or prolong the recovery, and a stand-down releases the hold of a halted partition like any recreation. Observed live: when the instance rejoins after the cool-down the broker rebalances and the failing partition came back to it, so the stand-down relieves the starvation for the length of the cool-down without ending it.
- **Cost, accepted.** Each recreation re-initializes the healthy partitions from their checkpoints, so the batch in flight on each is delivered again (handlers must be idempotent), and other instances in the same consumer group may see partitions handed over. The owning instance retries itself; the only deliberate hand-over is the stand-down, which revokes every partition of the instance for the cool-down (a lone instance consumes nothing meanwhile). Nothing skips data: replay always starts from the stored position.

---

### 15.1 Transport Internals (Azure Event Hubs)

`Flowly.AzureEventHubs` is the stream-only transport: `AzureEventHubsClient` implements `IStreamCapableMessageBusClient`, `IPartitionedStreamCapableMessageBusClient` and `IStreamStartOffsetResolver` and not `IMessageBusClient`, so it is never the primary provider and the capability-aware routing never sends it queue messages, events, jobs, calls or dead letter sources. It overrides `CreateStreamSender`; `CreateStreamProcessor` returns an `EventHubsStreamProcessor<T>` and `CreatePartitionedStreamConsumer` an `EventHubsPartitionedStreamConsumer<T>`. Both validate that `MessageBusProcessorOptions.ConsumerName` is a valid consumer group name (`EventHubsConsumerGroup`: `"$Default"`, or 1 to 50 letters, digits, `.`, `-`, `_`, starting and ending alphanumeric) and fail with a message naming it otherwise.

Registration (`AzureEventHubsRegistration`): `UseAzureEventHubs(connection, name?, partitionOwnershipContainer?, loadBalancingInterval?, partitionOwnershipExpiration?, maxMessageSizeBytes?, enableHealthCheck?)` and `UseAzureEventHubs(fullyQualifiedNamespaceOrConfigKey, credential, name?, partitionOwnershipContainer?, loadBalancingInterval?, partitionOwnershipExpiration?, maxMessageSizeBytes?, enableHealthCheck?)`, flat optional parameters, no options delegate, no `createTopology`. `enableHealthCheck` registers `AzureEventHubsHealthCheck` through `AddHealthChecks()` under `TransportRegistrationHelper.BuildHealthCheckName("azure-event-hubs", effectiveName)` with the tag `azure-event-hubs`: on every run it reads `IEventHubsInspector.GetEventHubInfo` (the call the startup validator makes) of every stream queue registered on the provider (the provider's `ProviderQueueManifest` queues that `StreamQueueManifest` marks as streams, read at check time because handlers register after the provider), concurrently, under one 5 second timeout (`AzureEventHubsHealthCheck.DefaultTimeout`, applied through a `TimeProvider`-driven `CancellationTokenSource`). A failed probe, a missing event hub or the timeout is `Unhealthy` naming the event hubs (the exception, or an `AggregateException`, is on the result), there is no `Degraded` and nothing is cached; no registered event hub is `Healthy`. It is independent of `AddMessageStreamHealthCheck()` (partition state model). The two intervals are validated at registration by `EventHubsOwnershipOptions.Create` (greater than zero; the effective expiration, defaulting to the SDK's 2 minutes, must be greater than the effective interval, defaulting to 30 seconds). Default provider name `azure-event-hubs` (a provider registered after another one needs an explicit `name`), `MessagingSystem` `azure-event-hubs`. The SDK clients are created lazily per event hub through `IEventHubsClientFactory` (producer and inspector) and `IEventHubsProcessorFactory` (consumer), so registering needs no network and no valid connection string: `FlowlyDesignTimeFactory.DiscoverQueues` runs `Configure` with placeholder configuration values. A connection string containing an `EntityPath` is rejected when the first event hub client is created (at startup, by the validator).

Topology: the provider is registered with `createTopologyOverride: false`, because `QueueRegistrarHostedService` only runs validators when topology creation is off; a host that asks for `createTopology: true` still gets the validator. The provider registers no `IMessagingTopologyCreator` at all (the queue creator is optional for a stream-only provider, see "Queue topology creation"), so there is nothing for the registrar to call. `AzureEventHubsTopologyValidator` (an `IMessagingTopologyValidator`, like `RabbitMqPartitionedStreamTopologyValidator`) checks for every stream queue of the provider that the event hub name is valid (1 to 256 characters of letters, digits, `.`, `-`, `_`, starting and ending alphanumeric), that the event hub exists (`EventHubsException` with `ResourceNotFound` or `ServiceCommunicationProblem` becomes an `InvalidOperationException` keeping the inner exception), that its partition ids are exactly `0..n-1` for `[StreamPartitions(n)]` or exactly `0` for a non-partitioned stream (`EventHubsPartitionIds`; the id-to-partition mapping lives only there), and that the optional partition ownership `BlobContainerClient` exists. It logs a warning for `[StreamRetention] MaxLengthBytes` (ignored), an information message for `MaxAgeSeconds` (retention is configured on the event hub and neither applied nor verified), and a warning when an event hub reports `IsGeoReplicationEnabled` while any `MessageStreamCheckpoint<T>` is registered in the service collection (offsets of the same data can differ between regions after a forced failover). The hub side is exact: `IsGeoReplicationEnabled` is read for each event hub that has a stream registered on the provider, producer-only hubs included. The checkpoint side is host-wide: it only asks whether any `MessageStreamCheckpoint<T>` is registered anywhere in the host, not whether one belongs to a message type read from that event hub, so it can warn when no Event Hubs position is stored (a checkpoint only for a RabbitMQ stream handler next to a geo-replicated hub, or a hub the host only writes to with `IMessageRecorder`) and it never misses a checkpoint for a handler that reads a geo-replicated hub: it errs towards false positives. It is a single startup warning per event hub and never fails startup. Without a registered checkpoint nothing is stored and nothing can go stale; the failover claim rests on Azure documentation, not on a run against the service. There is no reconciliation, Flowly never creates event hubs, and a live partition count change is unsupported.

Producing: `EventHubsStreamSender` sends one `EventData` per message through `IEventHubsProducer` (the SDK adapter `EventHubsProducerClientAdapter` creates a one-event `EventDataBatch` with `CreateBatchOptions.PartitionKey` and maps a failed `TryAdd` to `MessageTooLargeException`). `MessageProperties.PartitionKey` is used as the service-side Event Hubs partition key only for a partitioned contract (ignored otherwise); without a key no partition is specified and the service distributes round robin. The partition index a key maps to differs from RabbitMQ and InMemory, which hash client-side with FNV-1a. Body: UTF-8 JSON; message id, correlation id, `flowly-retry-count` (when above zero), `traceparent`/`tracestate` and the custom message properties travel as event properties; session id, scheduled enqueue time, reply-to and delivery count are not sent. `SendEmptyMessage` and `SendRawMessage` throw `NotSupportedException`.

Consuming: the SDK type is a `PluggableCheckpointStoreEventProcessor<EventProcessorPartition>` subclass (`EventHubsSdkProcessor`, a one-to-one delegation to `IEventHubsPartitionCallbacks`, created through `IEventHubsProcessorFactory`) so the stock SDK load balancing owns partition ownership. Ownership is stored in a `BlobCheckpointStore` over the configured `partitionOwnershipContainer`, or in an `InMemoryPartitionOwnershipStore` (one per processor, no storage) when none is configured; Flowly never calls `UpdateCheckpointAsync`, and the in-memory store throws if anything does. Start positions come through the `GetCheckpointAsync` override: it returns `null` for the SDK's start-up probe partition id `-1` and otherwise an `EventProcessorCheckpoint` whose `StartingPosition` is what Flowly resolved, so a stale or foreign checkpoint blob in the container is never consulted. The consumer group is `MessageBusProcessorOptions.ConsumerName`; a missing consumer group surfaces as `ResourceNotFound` from `StartProcessingAsync` and is rethrown as an `InvalidOperationException` naming the group and how to fix it.

`EventHubsStartPositions` maps `StartPosition` to `EventPosition` in one place: `First` is `Earliest`, `Last` is `Latest`, `Offset(n)` is `FromSequenceNumber(n - 1, isInclusive: false)` (so a stored position `p` resumes with `Offset(p + 1)`, which is the exclusive form that stays valid on an empty or caught-up partition; a negative offset is treated as `0`, giving `-1`), and `Timestamp` is `FromEnqueuedTime` (kind `Unspecified` is UTC). The SDK's `CheckpointPosition` is not used: its constructor that takes only a sequence number is marked obsolete (the service does not guarantee that a sequence-number-only checkpoint works for every resource configuration) and the others need a string offset, which Flowly's `long` stream offset cannot carry, whereas `EventPosition.FromSequenceNumber` is not obsolete. `MessageProperties.StreamOffset` is `EventData.SequenceNumber`.

`EventHubsPartitionedStreamConsumer<T>` translates the SDK callbacks into `IPartitionedStreamConsumer<T>`: the start position of a newly initialized partition is resolved once per assignment through the `resolveStartPosition` delegate and shared by the SDK's `GetCheckpointAsync` and `OnInitializingPartitionAsync` calls in whichever order they arrive; a failure is logged and thrown to the SDK before the partition's processor exists, so no loop starts for a partition with an unknown position. `OnInitializingPartitionAsync` raises `PartitionAssigned` with an `EventHubsPartitionProcessor<T>` (a partition initialized again without being reported lost first revokes the live processor first); `OnPartitionProcessingStoppedAsync` with `OwnershipLost` raises `PartitionRevoked` and logs the loss (a warning naming the consumer group when no container is configured, since another process reading the same group is then possible; information otherwise); `Shutdown` raises nothing, because `StopAsync` of the background service already stops the loops. A partition whose start position resolution failed is remembered by the consumer (a set under its lock, cleared by `InitializePartition`); with a container, `OwnershipObservingCheckpointStore` (a `CheckpointStore` decorator created by `EventHubsProcessorFactory`, which gives the processor an explicit identifier) reports every non-expired ownership record of another identifier from each load balancing listing through `IEventHubsPartitionCallbacks.PartitionOwnedByAnotherInstance`, and the consumer then raises `PartitionRevoked` once for a remembered partition, ordered against assignment by a per-partition gate that the report takes without waiting. The shared service removes only the `Waiting` entry it recorded for such a partition (`IStreamPartitionStateRegistry.Remove(key, expectedVersion)`), so a waiting partition taken over by another instance stops being reported within about one load balancing cycle; without a container nothing is observed. A partition id that is not a number below the declared partition count throws. Batches are dispatched to the processor of their partition, one `ProcessMessage` call per event; a halted partition blocks the batch callback of that partition because the runner holds the failed batch and stops taking events (the awaited `ProcessMessage` delegate does not complete) until the partition is resumed, lost, the host stops or the SDK cancels the batch, so the SDK keeps the ownership and only that partition halts; a processor that was stopped or disposed blocks the callback too, until released. Errors with a partition go to that partition's `ProcessError`; errors without one (load balancing and storage problems) are logged at most once per 30 seconds (`EventHubsErrorThrottle`). `EventHubsStreamProcessor<T>` is the non-partitioned counterpart for the single partition `0`: it receives the start position Flowly resolved, resumes after the last event it handed to the handler loop when the SDK initializes the partition again, reports a lost partition through `ProcessError` (`CreateStreamProcessor` has no logger), `StopProcessing` only stops dispatching and `DisposeAsync` stops the SDK processor.

`EventHubsStartOffsetResolver` (`IStreamStartOffsetResolver`) reads the partition properties: `Last` is `LastEnqueuedSequenceNumber + 1` (`0` for an empty partition), `First` is `BeginningSequenceNumber` (at least `0`), `Offset(n)` is `n` (at least `0`), and `Timestamp(t)` is resolved only when the partition is empty or `t` is later than `LastEnqueuedTime` (then the same as `Last`), otherwise `null` because Event Hubs cannot translate a time into a sequence number without reading events. The seed saved by `MessageStreamCheckpointHelper` is the resolved offset minus one, so an empty partition stores `-1`, which resumes with `FromSequenceNumber(-1, isInclusive: false)`.

The consuming and producing behaviour was run against Microsoft's Event Hubs emulator (and Azurite for the blob container) with `Azure.Messaging.EventHubs` 5.12.2; `docs/ai/message-streaming-verification.md` ("Azure Event Hubs emulator") lists what was observed, with the versions, and what was not (retention floors, service limits and tiers, Entra authentication, geo-replication, real-namespace latencies). The unit tests run against fakes of the SDK processor and stay offline; the opt-in emulator tests are in `tests/Flowly.AzureEventHubs.Tests/Emulator` (skipped unless `FLOWLY_EVENTHUBS_EMULATOR_CONNECTION` is set, see `Emulator/docker-compose.yaml`).

### 16. Naming & Conventions

- Message types are plain `record` or `class` types — no base class required for regular messages
- Job message types must implement `IJobMessage`
- Queue names use kebab-case and are derived from the message type name automatically (see section 8)
- Only add `[QueueName]` to a message contract when the auto-generated name is wrong
- Handler classes are named `<MessageType>Handler` by convention
- Recurring job classes are named `<Description>RecurringJob` or `<Description>Job` by convention
- One `Configuration` subclass (a.k.a. `Flowly.Configuration`) per deployable project/service

---

### 17. Testing Conventions

Tests live in `Flowly.Tests/`, which mirrors the source tree structure:

```
Flowly/MessageInfrastructure/KebabCaseTopologyNameResolver.cs
Flowly.Tests/MessageInfrastructure/KebabCaseTopologyNameResolverTests.cs
```

Each test file contains one outer class named `{ClassName}Tests`. Each method under test gets a nested `public class` named after that method. All `[Fact]` tests for a method live inside it:

```csharp
public class KebabCaseTopologyNameResolverTests
{
    public class ResolveQueueName
    {
        [Fact]
        public void WithQueueNameAttribute_ReturnsAttributeValue() { ... }

        [Fact]
        public void MessageSuffix_TwoWords_StripsSuffixAndKebabCases() { ... }
    }

    [QueueName("custom-queue")]
    private record OrderPlacedMessage;

    private record SomeQueryMessage;
}
```

Rules:
- No comments in test files — names must be self-explanatory
- Private fixture types (records, stubs) go on the outer class, below the nested test classes
- Test method names describe the scenario and expected outcome, without repeating the method name

---

### 18. Key File Locations

| What | Where |
|---|---|
| Core interfaces | `Flowly/MessagingAbstractions/` |
| DI registration | `Flowly/MessageInfrastructure/Registration/` |
| Background services | `Flowly/MessageInfrastructure/BackgroundServices/` |
| Stream partition state model, health check | `Flowly/MessageInfrastructure/StreamPartitions/`, `Flowly/MessageStreamHealthCheckRegistrationExtensions.cs` |
| Event handler base class | `Flowly/MessageInfrastructure/Events/EventHandlerBase.cs` |
| Event registration extensions | `Flowly/MessageInfrastructure/Events/Registration/` |
| Event background service | `Flowly/MessageInfrastructure/Events/BackgroundServices/EventHandlerBackgroundService.cs` |
| Topology name resolver interface | `Flowly/ITopologyNameResolver.cs` |
| Default topology name resolver | `Flowly/MessageInfrastructure/KebabCaseTopologyNameResolver.cs` |
| Event topology interfaces | `Flowly/MessagingAbstractions/IEventTopologyCreator.cs`, `IEventCapableMessageBusClient.cs` |
| Recurring job infra | `Flowly/MessageInfrastructure/RecurringJobs/` |
| Handler step API | `Flowly/HandlerStep.cs`, `HandlerStepContext.cs`, `HandlerStepDelegate.cs`, `HandlerStepRegistrationExtensions.cs` |
| Handler step runner, registry, start-up validator | `Flowly/MessageInfrastructure/HandlerSteps/` |
| Send step API | `Flowly/SendStep.cs`, `SendStepContext.cs`, `SendStepDelegate.cs`, `SendStepRegistrationExtensions.cs` |
| Send step runner, registry, system-message marker | `Flowly/MessageInfrastructure/SendSteps/` |
| Non-retryable failures | `Flowly/MessageRejectedException.cs`, `Flowly/MessageInfrastructure/NonRetryableExceptionClassifier.cs`, `FlowlyOptions.NonRetryable<T>()` |
| Handler attributes | `Flowly/MessageInfrastructure/Receivers/` (e.g. `RetryPolicyAttribute.cs`) |
| Azure SB wiring | `Flowly.AzureServiceBus/AzureServiceBusRegistration.cs` |
| Azure SB settlement | `Flowly.AzureServiceBus/ReceivedMessage.cs` |
| Azure SB dead letter receiver | `Flowly.AzureServiceBus/DeadLetterReceiver.cs` |
| RabbitMQ wiring | `Flowly.RabbitMQ/RabbitMqRegistration.cs` |
| RabbitMQ topology creation | `Flowly.RabbitMQ/RabbitMqMessagingTopologyCreator.cs` |
| RabbitMQ retry DLX validation | `Flowly.RabbitMQ/RabbitMqRetryTopologyValidator.cs` |
| RabbitMQ partitioned stream topology validation | `Flowly.RabbitMQ/RabbitMqPartitionedStreamTopologyValidator.cs`, `Flowly.RabbitMQ/RabbitMqPartitionedStreamCountVerifier.cs` |
| RabbitMQ connection pool | `Flowly.RabbitMQ/RabbitMqConnectionPool.cs` |
| Azure Event Hubs wiring | `Flowly.AzureEventHubs/AzureEventHubsRegistration.cs` |
| Azure Event Hubs stream sender | `Flowly.AzureEventHubs/EventHubsStreamSender.cs` |
| Azure Event Hubs topology validation | `Flowly.AzureEventHubs/AzureEventHubsTopologyValidator.cs` |
| Azure Event Hubs health check | `Flowly.AzureEventHubs/AzureEventHubsHealthCheck.cs`, `AzureEventHubsRegistration.cs` |
| Azure Event Hubs SDK processor adapter | `Flowly.AzureEventHubs/EventHubsSdkProcessor.cs` |
| Azure Event Hubs partitioned consumer | `Flowly.AzureEventHubs/EventHubsPartitionedStreamConsumer.cs` |
| Azure Event Hubs non-partitioned processor | `Flowly.AzureEventHubs/EventHubsStreamProcessor.cs` |
| Azure Event Hubs start offset resolver | `Flowly.AzureEventHubs/EventHubsStartOffsetResolver.cs` |
| InMemory wiring | `Flowly.InMemory/InMemoryRegistration.cs` |
| InMemory broker (channel store) | `Flowly.InMemory/InMemoryBroker.cs` |
| InMemory scheduler | `Flowly.InMemory/InMemoryScheduler.cs` |
| InMemory stream log | `Flowly.InMemory/InMemoryStreamLog.cs` |
| InMemory stream processor | `Flowly.InMemory/InMemoryStreamProcessor.cs` |
| Job DB entities | `Flowly.Jobs/DatabaseModel/` |
| Job domain models | `Flowly.Jobs/Model/` |
| Job DI extensions | `Flowly.Jobs/Registration/` |
| Job schedulers | `Flowly.Jobs/BackgroundServices/` |
| Dead letter entity | `Flowly.DeadLetters/DatabaseModel/DeadLetter.cs` |
| Dead letter ingestion | `Flowly.DeadLetters/BackgroundServices/DeadLetterIngestionBackgroundService.cs` |
| Dead letter registration | `Flowly.DeadLetters/Registration/DeadLetterTrackingRegistrationExtensions.cs` |
| CLI tool entry | `Flowly.Tool/Program.cs` |
| Aspire sample | `Samples/AzureServiceBus/Aspire/` |

---

### 19. Current State Notes

- Azure Service Bus, RabbitMQ and InMemory are implemented queue transports; Azure Event Hubs is a stream-only transport that records and consumes message streams and validates its topology
- The abstraction layer (`ITransportClient`, `IMessageBusClient`, `IStreamCapableMessageBusClient`, etc.) is transport-agnostic; a transport implements the capability interfaces its broker supports, and Flowly fails at registration when a handler or submitter registration needs a capability the resolved provider lacks
- Routing is capability-aware: a contract without `[ProviderAffinity]` goes, per capability (queue message, event, stream), to the first registered provider that supports it; the primary provider is the first registered queue-capable provider
- Retry delay: ASB uses `ScheduledEnqueueTime`; RabbitMQ uses per-message TTL (`x-expiration`) on a `.retry` queue with DLX routing back to the main queue
- When `createTopology: false` on RabbitMQ, the retry topology is validated at startup via `RabbitMqRetryTopologyValidator` — missing queues cause `InvalidOperationException`
- Dead letters can be listed, requeued and discarded through `IDeadLetterService` and the Dashboard's HTTP endpoints; the requeue sends the stored message unchanged unless an optional replacement body is given (service overload, Management API `messageBody`, `-MessageBody`, the Dashboard requeue dialog), in which case the original stays in `MessageBody` and the replacement is recorded in `ReplacementMessageBody`. The Dashboard requeue records the signed-in user (`Identity.Name`, then `sub`/`NameIdentifier`, cut to 200 characters; nothing when unauthenticated) as `RequeuedBy` and answers `415` when the request has a body that is not `application/json` instead of silently requeueing the stored body. Its requeue and discard endpoints answer `404` for an unknown id and `409` when the dead letter is not in a state that allows the operation (the service's `DeadLetterStatusConflictException`, the same condition the Management API answers `409` for); a rejected replacement body is `400`, and any other failure (including other `InvalidOperationException`s such as a missing transport provider or a client without event support) surfaces as the host's standard `500`. The Dashboard's `GET api/dead-letters` takes the optional `status`, `skip` and `take` (1 to 1000) query parameters, filters and pages in the database through `QueryDeadLetters`, and with `take` returns the number of matches in the `X-Total-Count` response header; without parameters it still returns every dead letter as a JSON array. The Dashboard dead letters UI supports multiselecting pending messages (per-row, shift-click range, page select-all, and select-all pending via `GET api/dead-letters/pending-ids`) and bulk requeue/discard via `POST api/dead-letters/requeue` and `POST api/dead-letters/discard` (`{ messageIds }`, up to 1000 ids, deduplicated, returning `{ succeeded, failed }`; both behind the submit/mutation policy)

---

### 20. Claude Code Skills

The Flowly repository ships skills under `.claude/skills/`. Each skill is a directory containing a `SKILL.md` file that provides step-by-step scaffolding guidance. Users can copy any skill directory into their own project's `.claude/skills/` folder to make it available as a slash command in Claude Code.

#### Transport setup

| Directory | Command | Purpose |
|---|---|---|
| `flowly-setup-rabbitmq/` | `/flowly-setup-rabbitmq` | RabbitMQ setup — template-first for new projects, manual wiring for existing ones |
| `flowly-setup-azure-service-bus/` | `/flowly-setup-azure-service-bus` | Azure Service Bus setup — template-first for new projects, includes emulator config and Aspire integration |
| `flowly-setup-azure-event-hubs/` | `/flowly-setup-azure-event-hubs` | Azure Event Hubs (stream-only) setup — template-first for new projects, event hub and consumer group declaration, partition ownership, emulator config and Aspire integration |
| `flowly-setup-inmemory/` | `/flowly-setup-inmemory` | InMemory transport setup — no broker required; template-first for new projects |
| `flowly-setup-aspire/` | `/flowly-setup-aspire` | Full .NET Aspire solution setup for any transport |

#### Handler scaffolding

| Directory | Command | Purpose |
|---|---|---|
| `create-message-handler/` | `/create-message-handler <MessageName>` | Scaffold message contract, `MessageHandler<T>` subclass, and registration |
| `create-batch-handler/` | `/create-batch-handler <MessageName>` | Scaffold message contract, `BatchMessageHandler<T>` subclass, and registration. Supports optional `[RetryPolicy]` (handler must be idempotent). No dead letter tracking. |
| `create-job-handler/` | `/create-job-handler <MessageName>` | Scaffold job message (`IJobMessage`), `JobHandler<T>` subclass, and registration. Requires job tracking. |
| `create-event-handler/` | `/create-event-handler <EventName>` | Scaffold event contract, `EventHandlerBase<TEvent>` subclass, and registration |
| `create-event-submitter/` | `/create-event-submitter <EventName>` | Scaffold event contract, `AddEventSubmitter<TEvent>()` registration, and `IEventSender` publishing |
| `create-call-handler/` | `/create-call-handler <MessageName>` | Scaffold RPC call message (`IReturns<T>`), `CallHandler<T, TReturn>`, and sender/receiver registration |
| `create-message-stream-handler/` | `/create-message-stream-handler <MessageName>` | Scaffold stream message contract, `MessageStreamHandler<T>` subclass, and optional `IMessageRecorder` producer side (RabbitMQ, InMemory, or Azure Event Hubs) |
| `create-recurring-job/` | `/create-recurring-job <HandlerName>` | Scaffold `RecurringJobHandler` subclass with `[RecurringJob]` attribute and registration |
| `create-handler-step/` | `/create-handler-step [StepName]` | Scaffold a handler step (`HandlerStep<T>`, receiver) or send step (`SendStep<T>`, sender): step class, optional marker interface, `AddHandlerStep` / `AddSendStep` registration, recipes for audit, logging scope, validation (`MessageRejectedException`), idempotency, unit of work and sender-side authorization through an `IHttpContextAccessor`-backed `ICurrentUser` |

#### Infrastructure

| Directory | Command | Purpose |
|---|---|---|
| `add-jobtracking/` | `/add-jobtracking` | Add job state tracking — inline in a project's `FlowlyConfiguration` or as a standalone `JobTracker` project |
| `add-deadletter/` | `/add-deadletter` | Add dead letter tracking — inline or as a standalone project |
| `add-message-stream-persistence/` | `/add-message-stream-persistence <MessageName>` | Add built-in database-backed checkpoint persistence (`Flowly.MessageStreams` — SQL Server, PostgreSQL, or SQLite) to an existing `MessageStreamHandler<T>` (RabbitMQ or Azure Event Hubs) |
| `add-message-stream-checkpoint/` | `/add-message-stream-checkpoint <MessageName>` | Scaffold a hand-rolled `MessageStreamCheckpoint<T>` against custom storage for an existing `MessageStreamHandler<T>` (RabbitMQ or Azure Event Hubs) |
| `add-dashboard/` | `/add-dashboard` | Add the Flowly management Dashboard — standalone project or embedded in an existing web project |
| `add-opentelemetry/` | `/add-opentelemetry` | Add Flowly OpenTelemetry metrics and tracing |
| `create-contracts-assembly/` | `/create-contracts-assembly` | Create a shared `*.Messages` / `*.Contracts` project for multi-service solutions |

> **Skills are deployed to user sites — they must be self-contained.**
> Skills are synced into `src/Flowly.Templates/content/flowly-skills/` via the `SyncSkills` MSBuild target and shipped to end-users as part of the `Flowly.Templates` NuGet package. When a user runs `dotnet new flowlyskills` (`.claude/skills/`, or `.github/skills/` with `--agent copilot`), only the skill folders land in their project — nothing from `.claude/rules/`, `docs/`, or anywhere else in this repository. Therefore:
> - Skills must **not** reference files that only exist in this repository (e.g. `.claude/rules/*.md`, source projects, local tooling scripts).
> - Any instruction a skill needs to give must be **embedded inline** in the `SKILL.md` itself.
> - Tools like the `flowly` CLI must be installed from NuGet (`dotnet tool install --global Flowly.Tool`), not built from source — user sites do not have `Flowly.Tool/Flowly.Tool.csproj`.

> **Design principle — setup skills prefer Flowly.Templates.**
> Skills that set up a new Flowly project or solution use `dotnet new flowly`, `dotnet new flowlyapp`, or `dotnet new flowlyaspireapp` as the primary path rather than manually writing packages and configuration. The templates produce correct, tested, and version-consistent scaffolding; reimplementing it in a skill creates drift. The manual wiring path (add packages, write `FlowlyConfiguration`, wire `Program.cs`) is the fallback when a template is not applicable — specifically when adding Flowly to an existing project that was not created via a template.

> **Maintenance note — keep setup skills in sync with templates:**
> The `flowly-setup-rabbitmq`, `flowly-setup-azure-service-bus`, `flowly-setup-azure-event-hubs`, and `flowly-setup-inmemory` skills document both the template path and the manual path. When a template's flag set, generated file layout, or default wiring changes, update the corresponding setup skill's template step in the same change.

> **Maintenance note — keep `add-jobtracking` in sync with the `flowlyapp` template:**
> The `add-jobtracking` skill's standalone JobTracker option mirrors the `JobTracker/` project scaffolded by `dotnet new flowlyapp --jobs`. Whenever the template's `JobTracker/` project structure changes (new packages, changed connection string names, `Program.cs` wiring, `appsettings` layout, or `launchSettings.json`), update `.claude/skills/add-jobtracking/SKILL.md` in the same change so the skill stays consistent with what the template produces.

> **Maintenance note — keep `add-opentelemetry` in sync with the `flowly-project`, `flowlyapp`, and `flowlyaspireapp` templates:**
> The `add-opentelemetry` skill's wiring (`builder.AddFlowlyOpenTelemetry()` for fresh setups; `.WithMetrics(m => m.AddFlowlyInstrumentation()).WithTracing(t => t.AddFlowlyInstrumentation())` for composing into an existing pipeline or Aspire's `ServiceDefaults`) mirrors what `dotnet new flowly --opentelemetry`, `dotnet new flowlyapp --otel-export <value>`, and `dotnet new flowlyaspireapp` generate. The exporter wiring (`UseOtlpExporter()` / `AddZipkinExporter()`), the launchSettings env var `OTEL_EXPORTER_OTLP_ENDPOINT` produced by `--otel-export jaeger`, and the in-code service name (`builder.AddFlowlyOpenTelemetry("<Solution>.<Project>")`, plus `builder.Services.AddOpenTelemetry().WithTracing(t => t.AddAspNetCoreInstrumentation())` for HTTP-hosting projects) must match what the skill documents under the Jaeger path. Whenever the templates' OpenTelemetry package set, registration calls, or exporter wiring change, update `.claude/skills/add-opentelemetry/SKILL.md` in the same change.

When a user in a Flowly-based project asks you to add a handler, recurring job, or set up the transport, suggest the appropriate skill command if the skills are present in their `.claude/skills/` directory.

Skills must be kept current: whenever a registration method, handler base class, or scaffold pattern changes, update the relevant `SKILL.md` in the same commit. See `.claude/rules/skills-conventions.md` for the full maintenance rules.

#### `.claude/` folder audience split

The `.claude/` folder serves two distinct audiences — keep them separate:

| Directory | Audience | Contains |
|---|---|---|
| `.claude/rules/` | **Contributors** working on the Flowly source code | Coding conventions, test conventions, encapsulation rules, documentation requirements, etc. — things that govern how the Flowly library itself is written and maintained |
| `.claude/skills/` | **Users** of Flowly building their own solutions | Step-by-step scaffolding guidance invoked as slash commands in Claude Code |

Rules that describe how to *author or maintain* skills (contributor-facing meta-guidance) belong in `.claude/rules/skills-conventions.md` — not as standalone rule files alongside coding conventions. Transport-specific behavioral constraints that skills must account for (e.g. Azure Service Bus emulator not supporting topology creation) belong there too, since that is author guidance rather than end-user documentation.

---

## Common Tasks Cheat Sheet

| Task | What to do |
|---|---|
| Add a new message handler | Inherit `MessageHandler<T>`, register with `.AddMessageHandler<T, THandler>()` |
| Add retry to a handler | Add `[RetryPolicy(maxRetries: 3, delaySeconds: 30)]` to the handler class |
| Enable dead letter tracking | Call `AddSqlServerDeadLetterTracking(connStr)` once, then chain `.WithDeadLetterTracking()` after `AddMessageHandler` |
| Configure dead letter cleanup | Pass `configure: options => { options.DeleteRequeuedMessagesAfter = ...; }` to `AddSqlServerDeadLetterTracking` |
| Add a batch handler | Inherit `BatchMessageHandler<T>`, add attributes, register with `.AddBatchMessageHandler<>()` |
| Add a job handler | Inherit `JobHandler<T>`, register with `.AddJobHandler<>()` |
| Add a recurring job | Inherit `RecurringJobHandler`, add `[RecurringJob]`, register with `.AddRecurringJob<>()` |
| Add a stream handler (RabbitMQ, InMemory or Azure Event Hubs) | Inherit `MessageStreamHandler<T>`, set `StartPosition` in `Configure`, register with `.AddMessageStreamHandler<T, TH>()` |
| Record onto a stream (RabbitMQ, InMemory or Azure Event Hubs) | Inject `IMessageRecorder`, call `.Record(msg)`; register with `.AddMessageRecorder<T>()` |
| Configure job cleanup | Pass `configure: options => { options.DeleteCompletedJobsAfter = ...; }` to `AddSqlServerJobStateTracking` |
| Control the queue name | Add `[QueueName("name")]` to the **message contract** — only needed when auto-generation is wrong |
| Send a message | Inject `IMessageSender`, call `.Send(msg)` |
| Publish a fan-out event | Inject `IEventSender`, call `.RaiseEvent(event)` |
| Add an event subscriber | Inherit `EventHandlerBase<TEvent>`, register with `.AddEventHandler<TEvent, THandler>()` |
| Enable dead letter tracking for an event subscriber | Chain `.WithDeadLetterTracking()` after `.AddEventHandler<TEvent, THandler>()` — requires `AddSqlServerDeadLetterTracking`, `AddPostgresDeadLetterTracking`, or `AddSQLiteDeadLetterTracking` |
| Queue a tracked job | Inject `IJobMessageSender`, call `.QueueJob(msg)` |
| Query job state (read-only API) | Inject `IJobTrackingService`, call `.QueryJobs(JobQuery.ForUser(userId))`, `.QueryJobGroups(...)`, `.GetJob(id, scope)`, `.QuerySubmitters(...)`, `.GetJobs()` or `.GetRecurringJobs()` |
| Register read-only job access | Call `.AddJobStateTrackingClient(connStr)` in the API's `FlowlyConfiguration` |
| Manage dead letters | Inject `IDeadLetterService`, call `.Requeue(id)` or `.Discard(id)` |
| Add a new queue | Just add a handler — queue is registered automatically from the message type |
| Generate emulator config | `flowly azure-service-bus emulator-config --project ./MyProject` |
| Inspect what queues a project uses | `flowly azure-service-bus queues --project ./MyProject` |

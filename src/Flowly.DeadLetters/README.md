# Flowly.DeadLetters

Dead letter tracking for [Flowly](https://rasmustherkelsen.github.io/flowly/). Captures dead-lettered messages into a database so you can inspect, requeue, or discard them. Requires a database backend package.

## Quick Start

Also install a database backend: `Flowly.DeadLetters.SqlServer` or `Flowly.DeadLetters.Postgres`.



```csharp
builder.AddFlowly(configure => configure
    .UseAzureServiceBus("AzureServiceBus")
    .AddSqlServerDeadLetterTracking("DeadLetters")
    .AddMessageHandler<OrderCreated, OrderCreatedHandler>()
    .WithDeadLetterTracking());    // opt-in per handler
```

`WithDeadLetterTracking()` registers a background service that reads from the broker's dead letter sub-queue and persists records to the `DeadLetters` database table.

## What Gets Stored

| Field | Description |
|---|---|
| `ProviderName` | The transport provider the message was dead-lettered on, as registered. The same queue or topic name can be tracked on two providers, and a requeue publishes to this provider. `null` only for a record written before the provider was tracked and not backfilled yet |
| `QueueName` | The queue the message came from |
| `MessageBody` | Raw message body (never deserialized) |
| `MessageProperties` | All metadata headers as JSON |
| `DeadLetteredAt` | When the message was dead-lettered |
| `DeadLetterReason` | Broker-provided reason |
| `Status` | `Pending`, `Requeued`, or `Discarded` |
| `ReplacementMessageBody` | The corrected body a message was requeued with, or `null` when the stored body was requeued as it was |

Every newly stored dead letter is reported once as the `flowly.deadletter.recorded` warning log event and counter, so an alert can fire on it; see *Failure events* in the documentation.

## Fix and requeue

`IDeadLetterService.Requeue(messageId, requeuedBy, replacementMessageBody)` republishes a corrected body instead of the stored one, with the stored properties. Every requeue publishes with a new message id, so a message that is dead-lettered again becomes a separate record. The stored `MessageBody` is never changed; the replacement is recorded in `ReplacementMessageBody`, and removed again if the publish fails. Only one of several concurrent requeues of the same dead letter publishes; the others fail with `DeadLetterStatusConflictException`, as does a discard that races a requeue. A replacement must not be empty, must not exceed 256 KiB as UTF-8 and must be valid JSON when the stored body is JSON (`InvalidReplacementMessageBodyException` otherwise). The Dashboard requeue dialog, the Management API (`messageBody`) and `Submit-FlowlyDeadLetter -MessageBody` expose the same option.

## Same queue name on two providers

A queue (or an event topic and subscription) with the same name can be opted into dead letter tracking on two providers in one service: ingestion runs once per (provider, queue), both providers' dead letters are stored with their `ProviderName`, and a requeue publishes to the provider the dead letter was dead-lettered on. Provider and queue names are compared case-insensitively when deciding whether a registration is a duplicate. `DeadLetterQuery.ProviderName` (Management API `provider`, `Get-FlowlyDeadLetter -ProviderName`) lists one provider's dead letters. A message id identifies a dead letter whatever its provider (it is the primary key), so requeue and discard still take only the message id.

The `ProviderName` column is added by an EF Core migration and is nullable, so it applies to a populated table. When the built-in migrations run (`enableMigrations: true`, the default), the host then assigns to the rows that have none the provider of the ingestion registered for their queue or topic and subscription (case-insensitive, first match), which is the provider a requeue picked before. Rows that match no registration in that host keep a `null` provider, as do all rows with `enableMigrations: false` or in a host that only reads dead letters; they are requeued as before, to the provider registered for their queue, or else the primary provider. The host that requeues must register the provider under the same name as the host that ingested the dead letter, otherwise the requeue fails with an unknown provider error.

## Event Handlers

Dead letter tracking is also supported on `EventHandlerBase<TEvent>` handlers. The `SubscriptionName` field identifies which subscriber dead-lettered the event. Requeuing re-publishes to the topic so only the originating subscriber receives the message.

## Documentation

**https://rasmustherkelsen.github.io/flowly/**

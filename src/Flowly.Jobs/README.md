# Flowly.Jobs

Job state tracking and CRON scheduling for [Flowly](https://rasmustherkelsen.github.io/flowly/). Track long-running work through `Created → Started → Completed / Failed` with persistent state in SQL Server or PostgreSQL.

## Quick Start

Also install a database backend: `Flowly.Jobs.SqlServer` or `Flowly.Jobs.Postgres`.



### Define a job message

```csharp
public record ProcessReportJob(Guid ReportId, DateOnly Period) : IJobMessage
{
    public string Description => $"Process report {ReportId}";
    public string JobTypeName => nameof(ProcessReportJob);
}
```

### Write a job handler

```csharp
[RetryPolicy(maxRetries: 2, delaySeconds: 120)]
public class ProcessReportJobHandler : JobHandler<ProcessReportJob>
{
    public override async Task Handle(IJobMessageContext<ProcessReportJob> ctx)
    {
        await ctx.SaveState(new { Step = "Fetching data" });
        var data = await FetchData(ctx.Message.ReportId, ctx.CancellationToken);
        await ctx.SaveState(new { Step = "Generating PDF", Rows = data.Count });
        await GeneratePdf(data, ctx.CancellationToken);
    }
}
```

The context also exposes `ctx.JobId` (the id `QueueJob` returned, unchanged across retries) and `ctx.Properties` (the transport-level `MessageProperties`, including the `CustomProperties` passed to `QueueJob`).

### Register and submit

```csharp
builder.AddFlowly(configure => configure
    .UseAzureServiceBus("AzureServiceBus")
    .AddSqlServerJobStateTracking("Jobs")
    .AddJobHandler<ProcessReportJob, ProcessReportJobHandler>()
    .AddJobSubmitter<ProcessReportJob>());
```

```csharp
public class ReportController(IJobMessageSender jobSender)
{
    public Task<JobId> StartReport(DateOnly period, CancellationToken ct)
        => jobSender.QueueJob(new ProcessReportJob(Guid.NewGuid(), period), ct);
}
```

### Tracing

With telemetry enabled, `QueueJob` starts a `flowly.send {queueName}` producer span (`messaging.message.id` is the `JobId`) and records the `flowly.message.submitter.*` metrics. The span of the internal message that creates the job record is its child, and so is the job handler's `flowly.handle {queueName}` span on the first delivery (on RabbitMQ and Azure Service Bus a retry is a child of the previous attempt's span). The span of the internal message follows the sampling decision of the job's span, so both are exported or neither is. A job message that implements `IOpenTelemetryTagsProvider` gets its custom tags on the send span and the handler span. When the span is started, `GetOpenTelemetryTags()` runs before anything is sent: when it throws, `QueueJob` throws that exception and no job is created. When no span is started (no listener, or the sampler drops it), the tag code does not run.

## Job states

A job is `Created` when it is queued, `Started` when a handler picks it up (each retry starts it again with the next `RetryAttempt`), and ends `Completed` or `Failed`. The tracking service records these states from internal messages that can arrive in any order, for example when a job fails within milliseconds. Every start, completion and failure carries its attempt number, and the tracker keeps the state of the latest attempt: a late start of an attempt whose end is recorded does not reopen the job, an end of an earlier attempt is ignored, and when a redelivered attempt both fails and completes, `Completed` wins. Job services of older Flowly versions send no attempt with completions and failures; their updates are applied in the order they arrive. Upgrading adds a database migration, and job and tracking services can be upgraded in any order; state messages queued before the upgrade and jobs recorded before it are applied in arrival order, as before.

## Hung jobs

Flowly sends an alive signal every 30 seconds while a job handler runs. A `Started` job with no sign of life for 30 minutes (neither a start nor an alive signal) is marked `Failed` with the fault reason `Hung job`; Flowly does not fail a job for its run time while its alive signals arrive. The broker's limit for an unacknowledged delivery still applies when a job exceeds the RabbitMQ `consumer_timeout` (30 minutes by default, depending on the broker version, the queue type and the configuration), and how the broker ends the delivery decides what happens to the running job. When the broker closes the consumer's channel (seen on RabbitMQ 3.13), the delivery's cancellation token is cancelled and its alive signal ends, and its completion is not recorded even when the handler finishes. When the broker cancels the consumer and leaves the channel open (seen for a quorum queue on RabbitMQ 4.4), the token is not cancelled: the handler keeps running, its alive signals continue and its completion can still be recorded. In both cases Flowly logs an error, resumes consuming the queue on a new channel and the broker delivers the message again, so the job runs again (job handlers must be idempotent). Resuming waits for the handler that is running on the channel being replaced, so with one handler at a time this process starts the second run only after the first has returned; with more than one concurrent handler the resume may wait for every handler still running on the old channel, which was not observed against a broker. Another consumer of the queue, such as another instance, can start the second run while the first is still going. After a cancelled consumer the first run can record `Completed` and the redelivered message still starts a second run. The job is shown as `Failed` (`Hung job`) only when no run has shown a sign of life within 30 minutes, until one starts; on Azure Service Bus the lock is renewed for at most 6 hours, after which the message can be delivered again. A job waiting for a delayed `[RetryPolicy]` retry is reported alive until the time the retry is scheduled for, so the delay may exceed 30 minutes. A job that was marked as hung but starts again or completes after all is corrected, unless `DeleteFailedJobsAfter` has already removed it. Keep the clocks of the job and tracking services synchronized.

## Recurring Jobs

```csharp
[RecurringJob("Nightly Report", "0 2 * * *")]
public class NightlyReportJob : RecurringJobHandler
{
    public override async Task Handle(CancellationToken ct)
        => await GenerateReport(ct);
}
```

```csharp
builder.AddRecurringJob<NightlyReportJob>();
```

The scheduler polls every 5 seconds and guarantees single execution across replicas using session-based queues.

A database or broker that becomes unavailable while the host runs does not stop it: the scheduler and the job maintenance service log the failure and try again on their next run. Runs that became due during a database outage are submitted once at the first check after it. A failed submission is tried again after one minute and a run can be executed twice around an outage, so make recurring jobs idempotent. Job state changes received while the database is unavailable are dead-lettered, not retried.

## Documentation

**https://rasmustherkelsen.github.io/flowly/**

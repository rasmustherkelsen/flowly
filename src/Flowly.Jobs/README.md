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

## Hung jobs

Flowly sends an alive signal every 30 seconds while a job handler runs. A `Started` job with no sign of life for 30 minutes (neither a start nor an alive signal) is marked `Failed` with the fault reason `Hung job`; Flowly does not fail a job for its run time while its alive signals arrive. The broker's limit for an unacknowledged delivery still applies: when a job exceeds the RabbitMQ `consumer_timeout` (30 minutes by default, depending on the broker version and configuration), the delivery is cancelled and its alive signal ends, its completion is not recorded even when the handler finishes, and that process stops consuming the queue, so the job is shown as `Failed` (`Hung job`) until the message is delivered again to another instance or to this one after a restart; on Azure Service Bus the lock is renewed for at most 6 hours, after which the message can be delivered again. A job waiting for a delayed `[RetryPolicy]` retry is reported alive until the time the retry is scheduled for, so the delay may exceed 30 minutes. A job that was marked as hung but starts again or completes after all is corrected, unless `DeleteFailedJobsAfter` has already removed it. Keep the clocks of the job and tracking services synchronized.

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

## Documentation

**https://rasmustherkelsen.github.io/flowly/**

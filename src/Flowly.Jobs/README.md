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

With telemetry enabled, `QueueJob` starts a `flowly.send {queueName}` producer span (`messaging.message.id` is the `JobId`) and records the `flowly.message.submitter.*` metrics. The span of the internal message that creates the job record is its child, and so is the job handler's `flowly.handle {queueName}` span on the first delivery (on RabbitMQ and Azure Service Bus a retry is a child of the previous attempt's span). The span of the internal message follows the sampling decision of the job's span, so both are exported or neither is. A job message that implements `IOpenTelemetryTagsProvider` gets its custom tags on the send span and the handler span. When the span is started, `GetOpenTelemetryTags()` runs before anything is sent: when it throws, `QueueJob` throws that exception and no job is created. When no span is started, because nothing listens to the Flowly activity source, the tag code does not run.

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

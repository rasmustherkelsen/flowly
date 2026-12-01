---
name: create-job-handler
description: Scaffold a new Flowly job handler — job message implementing IJobMessage, JobHandler<T> class, and registration snippet. Use when the user asks to add a new tracked job handler to a Flowly project. Job handlers persist state to a database and support retry; they do NOT support dead letter tracking.
arguments:
  - name: messageName
    description: "PascalCase job message class name, including the Message suffix. Example: ProcessOrderMessage"
    required: true
---

Scaffold a complete Flowly job handler for `$0`. Follow all steps below.

## Step 1 — Ask where to add the handler

Ask the user where to add `$0Handler`:

> "Where should I add the job handler? I can add it to an existing project in the solution, or scaffold a new one with `dotnet new flowly`. Which do you prefer?"

### If adding to an existing project

Ask for the project name or path and proceed to Step 2.

### If scaffolding a new project

Ask for a project name.

**Detect the transport automatically** before asking — only ask if there are multiple transports in play:

```bash
grep -r "UseRabbitMq\|UseAzureServiceBus\|UseInMemory" --include="*.cs" .
```

- **Exactly one transport found** → use it without asking. Proceed with that transport.
- **Multiple transports found** → ask the user which transport the new project should use (`rabbitmq`, `azureservicebus`, or `inmemory`).
- **Nothing found** → ask the user which transport to use.

**Detect or ask about the job state tracking backend:**

```bash
grep -rn "AddSqlServerJobStateTracking\|AddPostgresJobStateTracking\|AddSQLiteJobStateTracking" --include="*.cs" .
```

- **Match found** → use the same backend for the new project. Tell the user.
- **No match** → ask: SQL Server, PostgreSQL, or SQLite?

Then scaffold and add to the solution:

```bash
dotnet new flowly --transport <transport> --jobs --<backend> --no-http -n <Name> -o ./<Name>
dotnet sln add ./<Name>/<Name>.csproj
```

`--no-http` is correct for a background processor with no HTTP listener.

**For Azure Service Bus only** — the ASB emulator does not support dynamic topology creation. Patch `Program.cs` in the new project:

```csharp
// Change this:
builder.AddFlowly<FlowlyConfiguration>();

// To this:
builder.AddFlowly<FlowlyConfiguration>(options => options.CreateTopology = false);
```

> **Note:** the template generates `ProcessJobMessage.cs` and `ProcessJobHandler.cs` as example boilerplate. These are optional examples — the user can delete them if they only need the new handler.

Once the project is ready, proceed to Step 3 (Step 2 prerequisites are already met by the template).

## Step 2 — Verify job tracking prerequisites

> **Skip this step if the project was scaffolded in Step 1** — `--jobs` already configured everything.

### 2a — Check for Flowly.Jobs package reference

```bash
grep "Flowly.Jobs" <TargetProject>/<TargetProject>.csproj
```

If not present, add it:

```xml
<PackageReference Include="Flowly.Jobs" Version="*" />
```

### 2b — Check for job state tracking registration

```bash
grep -rn "AddSqlServerJobStateTracking\|AddPostgresJobStateTracking\|AddSQLiteJobStateTracking" --include="*.cs" .
```

- **Match found** → already configured. Proceed to Step 3.
- **No match** → stop and run `/add-jobtracking` first. Resume from Step 3 once it completes.

## Step 3 — Identify where message contracts live

Look for an existing contracts/messages project in the solution (e.g. `*.Messages`, `*.Contracts`). If one exists, add the job message there. If no contracts project exists, ask the user whether to create one (see `/create-contracts-assembly`) or place the record in the handler project under a `Messages/` folder.

## Step 4 — Create the job message contract

Add a `$0.cs` file in the contracts location:

```csharp
namespace <ContractsNamespace>;

public record $0 : IJobMessage
{
    // Add properties the handler needs
    public string JobTypeName { get; init; } = "<kebab-case-job-type-name>";
}
```

Rules:
- Use `record` (not `class`).
- Must implement `IJobMessage` (from `Flowly.Jobs`).
- `JobTypeName` is a stable string identifier for this job type — use kebab-case derived from the class name, e.g. `ProcessOrderMessage` → `"process-order"`.
- Do **not** add `[QueueName]` unless the auto-generated queue name (PascalCase → kebab-case, trailing `Message` stripped) is wrong or needs to be stable.
- A queued job must start within 1 day; otherwise it is marked `Failed` and its message is not run (retries and broker redeliveries still run). Add `[JobStartTimeout("7.00:00:00")]` (from `Flowly.Jobs`) to the contract when jobs may wait longer, for example behind a long backlog or a receiver that is down for days, and keep it at least as long as the handler's `[DefaultMessageTimeToLive]` (the receiver logs a warning at startup otherwise). It cannot be turned off.

Auto-generated queue name examples:
- `ProcessOrderMessage` → `process-order`
- `ImportDataMessage` → `import-data`

## Step 5 — Create the handler class

Create `<HandlerName>.cs` in the handler project (e.g. `Handlers/` or `JobHandlers/`). Strip the `Message` suffix and add `Handler`:

```csharp
using Flowly.Jobs;

namespace <HandlerProject>.Handlers;

internal class $0Handler : JobHandler<$0>
{
    public override async Task Handle(IJobMessageContext<$0> messageContext)
    {
        var message = messageContext.Message;

        // TODO: implement handler logic
        // Save custom state at any point:
        // await messageContext.SaveState(new { Progress = 50, Step = "processing" });
    }
}
```

Rules:
- Class must be `internal`.
- Use primary constructor when injecting dependencies.
- `IJobMessageContext<T>` provides:
  - `messageContext.Message` — the job message payload
  - `messageContext.JobId` — the `JobId` (`Flowly.Jobs.Model`) that `QueueJob` returned to the sender, unchanged across retries
  - `messageContext.Properties` — the transport-level `MessageProperties`, e.g. `messageContext.Properties.RetryCount` and the (unauthenticated) `messageContext.Properties.CustomProperties` passed to `QueueJob`
  - `messageContext.SubmittedBy` / `messageContext.CorrelationId` — who submitted the job and which batch it belongs to (`null` when not set, always for recurring jobs); pass them on in a `JobSubmitOptions` when the handler queues further jobs, nothing carries them along implicitly
  - `messageContext.SaveState(object state)` — persist arbitrary JSON state visible in the Dashboard
  - `messageContext.CancellationToken`
- Apply `[RetryPolicy(maxRetries: 3, delaySeconds: 60)]` on the class to retry on failure. The delay may be long: a job waiting for its retry is not considered hung.
- Flowly does not fail a job for its run time: it sends an alive signal every 30 seconds while the handler runs, and only a started job with no sign of life for 30 minutes is marked `Failed` (fault reason `Hung job`). The broker's limit for an unacknowledged message still applies: the RabbitMQ `consumer_timeout` (30 minutes by default; raise it for longer jobs) and 6 hours of lock renewal on Azure Service Bus. How RabbitMQ ends a delivery that exceeds its acknowledgement timeout was observed to depend on the broker version and the queue type:
  - RabbitMQ 3.13.7, classic queue: the broker closed the consumer's channel at the timeout. `messageContext.CancellationToken` was cancelled and the handler kept running. The alive signal ends with the token, and the job's completion is not recorded even if the handler finishes.
  - RabbitMQ 4.4.1, classic queue: the timeout was not enforced in the 164 seconds observed. The consumer stayed registered and the message stayed unacknowledged, so the job kept running as one attempt.
  - RabbitMQ 4.4.1, quorum queue: between 62 and 82 seconds the broker cancelled the consumer and the message returned to ready. The channel stayed open and the token was not observed to be cancelled, so the handler keeps running, its alive signals continue and its completion can still be recorded. With more than one handler at a time, deliveries the cancellation did not return stay on the channel; when one of them exceeded the timeout in turn the broker closed the channel as on 3.13.7 and the tokens were cancelled.
  - Other broker versions and queue types, and a classic queue on RabbitMQ 4.4 beyond 164 seconds, were not observed.

  After a closed channel or a cancelled consumer Flowly logs an error and resumes consuming the queue on a new channel, and the message can be delivered again, so the job runs a second time: keep the handler idempotent. Resuming waits for the handlers running on the channel being replaced, so this process starts the second run only after every handler running on that channel has returned. Another consumer of the queue, such as another instance, can start the second run while the first is still going. After a lost connection the RabbitMQ client's automatic recovery restores the consumer and the message is delivered again while the first run may still be going; that delivery waits until a handler of the queue is free, so this process never runs more handlers of the queue at the same time than its `MaxConcurrentCalls`, and with one handler at a time the second run starts only after the first has returned. After a cancelled consumer the first run can record `Completed` and the redelivered message still starts a second run. The job is shown as `Failed` (`Hung job`) only when no run has shown a sign of life within 30 minutes, and only until one starts. Pass `messageContext.CancellationToken` on, so that the handler stops when the broker closes the channel.
- Apply `[MaxConcurrentCalls(n)]` to allow parallel processing.
- **Job handlers do NOT support dead letter tracking** — the job DB record is the failure artifact. Do not chain `.WithDeadLetterTracking()` on the registration.

```csharp
// Optional — override queue settings
public override void Configure(HandlerQueueOptions options)
{
    options.MaxRetries = 3;
    options.RetryDelaySeconds = 60;
    options.MaxConcurrentCalls = 2;
}
```

## Step 6 — Register in FlowlyConfiguration

Find the `FlowlyConfiguration` subclass in the project and add the handler and submitter registrations:

```csharp
builder
    .AddJobHandler<$0, $0Handler>();
```

If the project also needs to **submit** jobs (not just process them), also add:

```csharp
builder.AddJobSubmitter<$0>();
```

### Sender-side usage

Inject `IJobMessageSender` in the sending service and call `QueueJob`:

```csharp
// Returns the assigned JobId for tracking
var jobId = await jobMessageSender.QueueJob(new $0
{
    // set properties
});
```

`QueueJob` returns a `JobId`; `IJobTrackingService.GetJob(jobId.InnerId, JobQuery.ForUser(userId))` (or `JobQuery.All()` for administrators) reads the job's progress, completion state and saved state. `QueryJobs` and `QueryJobGroups` list a user's jobs and batches with paging; the job row is written asynchronously, so it can be missing right after `QueueJob`.

To record who submitted the job and which batch it belongs to, pass `JobSubmitOptions` (both values are stored with the job and delivered to the handler):

```csharp
var jobId = await jobMessageSender.QueueJob(
    new $0 { /* set properties */ },
    new JobSubmitOptions { SubmittedBy = userId, CorrelationId = batchId },
    cancellationToken);
```

- `SubmittedBy` (at most 256 characters) must be unique and never reused for another user: not an e-mail address, UPN or `preferred_username` when jobs are filtered by it, never a display name. With Microsoft Entra ID use the `oid` claim when several applications share one job tracker (`sub` differs per app registration). Database case sensitivity differs.
- `CorrelationId` (at most 128 printable ASCII characters): one new value per batch.
- `null` means not set; an empty, whitespace or too long value (or control characters in `SubmittedBy`) throws `ArgumentException` before anything is sent. Do not call `QueueJob(message, default)`: it is ambiguous between the two overloads (CS0121).
- To take the submitter from the signed-in user automatically, add `builder.Services.AddHttpContextAccessor()` and, in the `FlowlyConfiguration`, `builder.AddJobSubmitterIdentity(services => services.GetRequiredService<IHttpContextAccessor>().HttpContext?.User)` (default claim: name identifier, or `sub`; pass a second argument such as `user => user.FindFirst("oid")?.Value` for another claim). An explicit `SubmittedBy` wins. There is no user in SignalR hubs, interactive Blazor, work continuing after a request, hosted services and job handlers: pass `SubmittedBy` explicitly there. `Task.WhenAll` over many `QueueJob` calls is safe; `Parallel.ForEachAsync` is not.
- The submitter is not authenticated (anyone who can publish to the queue can set it), may be personal data and is kept until job retention removes the job.

## Final step — Regenerate sbconfig.json (ASB emulator / Docker Compose only)

This step applies **only** when the solution uses the Azure Service Bus **emulator** running under Docker Compose. For the real Azure Service Bus or Aspire, skip this step.

Check whether a `sbconfig.json` exists:

```
find . -name "sbconfig.json" -not -path "*/node_modules/*"
```

**If found** → regenerate it using the `flowly` CLI — **do not manually edit it**. First, ensure the CLI is installed:

```bash
dotnet tool list --global | grep -q "flowly.tool" || dotnet tool install --global Flowly.Tool
```

If a `flowly` command fails after install, run `dotnet tool update --global Flowly.Tool` and retry.

```bash
flowly azure-service-bus emulator-config \
  --project ./<Project1> \
  --project ./<Project2> \
  --namespace EmulatorNamespace \
  --output ./sbconfig.json
```

Pass `--project` for every project in the solution that has a `FlowlyConfiguration`. Adjust `--namespace` to match the value in `docker-compose.yml`.

After regenerating, check for a `docker-compose.yml` referencing the ASB emulator. If found, offer to restart:

> "The emulator needs to be restarted to pick up the new queue. Should I run `docker compose down && docker compose up -d` for you?"

**If `sbconfig.json` not found** → this step does not apply. Skip it.

## Final step — Verify the build

```bash
dotnet build
```

Fix any errors before reporting the task as complete.

## Checklist

- [ ] Job tracking prerequisites confirmed (ran `/add-jobtracking` if missing)
- [ ] Job message contract created implementing `IJobMessage` with `JobTypeName`
- [ ] Handler class created (`internal`, inherits `JobHandler<$0>`, uses `IJobMessageContext<$0>`)
- [ ] Registered with `AddJobHandler` in `FlowlyConfiguration`
- [ ] Submitter added with `AddJobSubmitter` if this project also submits jobs
- [ ] (New project) Scaffolded with `dotnet new flowly --jobs`, added to solution with `dotnet sln add`
- [ ] (New project, ASB) `CreateTopology = false` patched in `Program.cs`
- [ ] (ASB Emulator / Docker Compose only) `sbconfig.json` regenerated; Docker restarted if emulator was running
- [ ] `dotnet build` passes with no errors

# Flowly.AzureServiceBus.Aspire

.NET Aspire AppHost integration for [Flowly](https://rasmustherkelsen.github.io/flowly/) with Azure Service Bus. Automatically discovers queues and events from your service's `FlowlyConfiguration` and registers them with the Azure Service Bus emulator.

## Setup

Reference the package with `IsAspireProjectResource="false"` in the AppHost `.csproj`:

```xml
<PackageReference Include="Flowly.AzureServiceBus.Aspire" IsAspireProjectResource="false" />
```

## Quick Start

```csharp
// AppHost Program.cs
var azureServiceBus = builder
    .AddAzureServiceBus("EmulatorNamespace")
    .RunAsEmulator();

var backendProcessor = builder.AddProject<Projects.BackendProcessor>("BackendProcessor");

// Auto-discovers queues from the project's FlowlyConfiguration
azureServiceBus.AddFlowly(backendProcessor);

backendProcessor
    .WithReference(azureServiceBus)
    .WaitFor(azureServiceBus);
```

## Message Time to Live

Queues and topics get the time to live configured in Flowly (`[DefaultMessageTimeToLive]`, 1 day by default; Flowly's internal job state queues ask for 14 days). When the Service Bus resource runs as the emulator (`RunAsEmulator`), a longer time to live is capped at 1 hour, the emulator's maximum; this happens when the AppHost starts, so `RunAsEmulator` may be called before or after `AddFlowly`. A real Azure Service Bus namespace keeps the configured value.

## RPC Call Handlers (AddCallSubmitter)

When a service registers an RPC call submitter with `AddCallSubmitter<TMessage>()`, it owns a reply queue per call queue, named `{callQueue}-reply-{InstanceName}` with the default kebab-case resolver (e.g. `call-reply-sender` for `CallMessage` and the instance name `sender`). The emulator must have these queues pre-created, so call `AddFlowly` for the **sender** project too — and pass the `instanceName` that matches `FlowlyOptions.InstanceName` set in the sender's `Program.cs`:

```csharp
// Sender's Program.cs (runtime)
builder.AddFlowly<FlowlyConfiguration>(options =>
{
    options.CreateTopology = false;
    options.InstanceName = "sender";   // determines the reply queue names
});

// AppHost Program.cs
azureServiceBus.AddFlowly(receiver);                         // registers the main queue
azureServiceBus.AddFlowly(sender, instanceName: "sender");   // registers the reply queues
```

Without `instanceName`, `AddFlowly` cannot form the correct reply queue names at design time and the call will fail at runtime because the queues do not exist in the emulator.

## Explicit Topology

For services that use inline `AddFlowly()` (no `FlowlyConfiguration` subclass), declare topology explicitly:

```csharp
azureServiceBus.AddFlowly(backendProcessor, topology =>
    topology
        .AddQueue("order-created")
        .AddEventSubscription<OrderProcessedEvent>("finance-order-processed-event-handler"));
```

## Documentation

**https://rasmustherkelsen.github.io/flowly/**

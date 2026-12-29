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

Queues and topics get the time to live configured in Flowly (`[DefaultMessageTimeToLive]`, 1 day by default; Flowly's internal job state queues ask for 14 days). Call reply queues are registered without Flowly's queue property overrides so they keep the broker defaults. When the Service Bus resource runs as the emulator (`RunAsEmulator`), a longer time to live is capped at 1 hour, the emulator's maximum; this happens when the AppHost starts, so `RunAsEmulator` may be called before or after `AddFlowly`. A real Azure Service Bus namespace keeps the configured value.

## RPC Call Handlers (AddCallSubmitter)

When a service registers an RPC call submitter with `AddCallSubmitter<TMessage>()`, it owns a reply queue per call queue, named `{callQueue}-reply-{InstanceName}` with the default kebab-case resolver (e.g. `call-reply-sender` for `CallMessage` and the instance name `sender`). The emulator must have these queues pre-created, so call `AddFlowly` for the **sender** project too. The instance name is read from the `InstanceName` property of the sender's `FlowlyConfiguration` (a `FlowlyDesignTimeFactory` member), so override it there; `AddFlowly<TConfiguration>()` at runtime uses the same value, unless the options delegate sets `FlowlyOptions.InstanceName`, which then wins at runtime but is not seen by the AppHost, so the reply queues would not match:

```csharp
// Sender's FlowlyConfiguration
public class FlowlyConfiguration : Configuration
{
    public override string? InstanceName => "sender";   // read by AddFlowly at design time

    public override void Configure(IFlowlyBuilder builder) =>
        builder.UseAzureServiceBus("AzureServiceBus").AddCallSubmitter<CallMessage>();
}

// Sender's Program.cs (runtime): the InstanceName override above is used here too
builder.AddFlowly<FlowlyConfiguration>(options => options.CreateTopology = false);

// AppHost Program.cs
azureServiceBus.AddFlowly(receiver);   // registers the main queue
azureServiceBus.AddFlowly(sender);     // registers the reply queues
```

If the configuration class does not override `InstanceName`, `AddCallSubmitter` throws `InvalidOperationException` ("`FlowlyOptions.InstanceName` must be set") at AppHost startup.

## Inline configurations

`AddFlowly(serviceBus, project, providerName)` only discovers queues and events from a `Configuration` subclass. A project that configures Flowly inline (no configuration class) is not supported and throws; move the configuration into a `Configuration` subclass.

## Documentation

**https://rasmustherkelsen.github.io/flowly/**

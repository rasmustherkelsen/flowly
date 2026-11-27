using Flowly;
#if (UseRabbitMQ)
using Flowly.RabbitMQ;
#elif (UseAzureEventHubs)
using Flowly.AzureEventHubs;
#else
using Flowly.AzureServiceBus;
#endif
using Flowly.OpenTelemetry;
#if (UseJobTracking)
using Flowly.Jobs;
#endif
#if (UseCallHandler || !UseStream || UseJobTracking || UseDeadLetterTracking)
using MyAspireApp.Messages;
#endif

namespace MyAspireApp.Dashboard;

internal class FlowlyConfiguration : Configuration
{
#if (UseCallHandler)
    public override string? InstanceName => "dashboard";

#endif
    public override void Configure(IFlowlyBuilder builder)
    {
#if (UseRabbitMQ)
        builder.UseRabbitMq(connection: "RabbitMQ");
#elif (UseAzureEventHubs)
        builder.UseAzureEventHubs(connection: "EventHubs");
#else
        builder.UseAzureServiceBus(connection: "AzureServiceBus");
#endif
#if (UseCallHandler || !UseStream || UseJobTracking || UseDeadLetterTracking)

#endif
#if (UseCallHandler)
        builder.AddCallSubmitter<MyMessage>();
#elif (!UseStream)
        builder.AddMessageSubmitter<MyMessage>();
#endif
#if (UseDeadLetterTracking)
        builder.AddMessageSubmitter<DeadLetterSampleMessage>();
#endif
#if (UseJobTracking)
        builder.AddJobSubmitter<ProcessJobMessage>();
#endif
#if (UseJobTracking && UseSqlServer)

        builder.AddJobStateTrackingClient("FlowlyJobs");
#endif
#if (UseJobTracking && UsePostgres)

        builder.AddJobStateTrackingClient("FlowlyJobs");
#endif
#if (UseJobTracking && UseSQLite)

        builder.AddJobStateTrackingClient("FlowlyJobs");
#endif
#if (UseDeadLetterTracking && UseSqlServer)

        builder.AddDeadLetterTrackingClient("FlowlyDeadLetters");
#endif
#if (UseDeadLetterTracking && UsePostgres)

        builder.AddDeadLetterTrackingClient("FlowlyDeadLetters");
#endif
#if (UseDeadLetterTracking && UseSQLite)

        builder.AddDeadLetterTrackingClient("FlowlyDeadLetters");
#endif

        builder.Services.AddOpenTelemetry()
            .WithMetrics(m => m.AddFlowlyInstrumentation())
            .WithTracing(t => t.AddFlowlyInstrumentation());
    }
}

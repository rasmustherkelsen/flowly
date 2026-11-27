using Flowly;
using Flowly.Dashboard;
using Dashboard;
#if (UseRabbitMQ)
using Flowly.MessageInfrastructure;
#endif
#if (UseOpenTelemetry)
using Flowly.OpenTelemetry;
#endif
#if (UseOtelExportDefault || UseOtelExportJaeger)
using OpenTelemetry;
#endif
#if (UseOpenTelemetry)
using OpenTelemetry.Trace;
#endif

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddFlowlyDashboard(options => options.PathPrefix = string.Empty);
#if (UseRabbitMQ && UseOpenTelemetry)
builder.AddFlowly<FlowlyConfiguration>(options => { options.CreateTopology = true; options.WithTopologyNameResolver<DotCaseTopologyNameResolver>(); options.EnableTelemetry = true; });
#elif (UseRabbitMQ)
builder.AddFlowly<FlowlyConfiguration>(options => { options.CreateTopology = true; options.WithTopologyNameResolver<DotCaseTopologyNameResolver>(); });
#elif (UseOpenTelemetry)
builder.AddFlowly<FlowlyConfiguration>(options => { options.CreateTopology = false; options.EnableTelemetry = true; });
#else
builder.AddFlowly<FlowlyConfiguration>(options => options.CreateTopology = false);
#endif
#if (UseOpenTelemetry)

// The service name Jaeger/Zipkin show for this process; OTEL_SERVICE_NAME or OTEL_RESOURCE_ATTRIBUTES overrides it.
builder.AddFlowlyOpenTelemetry("MyFlowlyApp.Dashboard");
builder.Services.AddOpenTelemetry().WithTracing(t => t.AddAspNetCoreInstrumentation());
#endif
#if (UseOtelExportDefault)

var useOtlpExporter = !string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);
if (useOtlpExporter)
    builder.Services.AddOpenTelemetry().UseOtlpExporter();
#endif
#if (UseOtelExportJaeger)

builder.Services.AddOpenTelemetry().UseOtlpExporter();
#endif
#if (UseOtelExportZipkin)

builder.Services.AddOpenTelemetry().WithTracing(t => t.AddZipkinExporter());
#endif

var app = builder.Build();

app.UseFlowlyDashboard();

app.Run();

using Flowly.InMemory;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace Flowly.Dashboard.Tests.Helpers;

internal static class DashboardTestApp
{
    public static WebApplication Create(Action<IFlowlyBuilder> configure, Action<FlowlyOptions>? configureOptions = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddFlowlyDashboard();
        builder.AddFlowly(
            options =>
            {
                options.InstanceName = "dashboard";
                configureOptions?.Invoke(options);
            },
            flowlyBuilder =>
            {
                flowlyBuilder.UseInMemory();
                configure(flowlyBuilder);
            });

        var app = builder.Build();
        app.UseFlowlyDashboard();

        return app;
    }
}

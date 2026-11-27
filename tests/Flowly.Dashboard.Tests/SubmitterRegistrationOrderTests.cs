using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flowly.InMemory;
using Flowly.Jobs;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Dashboard.Tests;

public class SubmitterRegistrationOrderTests
{
    public class RecorderAndAnotherSubmitterOfTheSameType
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithAnEventSubmitter_OffersTheEvent(bool recorderFirst)
        {
            await using var app = CreateApp(recorderFirst, builder => builder.AddMessageRecorder<OrderPlaced>(), builder => builder.AddEventSubmitter<OrderPlaced>());

            AssertOffersOnly<OrderPlaced>(app, SubmitterKind.Event);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithACallSubmitter_ListsTheCallWithoutImplyingThatItCanBeAnswered(bool recorderFirst)
        {
            await using var app = CreateApp(recorderFirst, builder => builder.AddMessageRecorder<GetOrderTotal>(), builder => builder.AddCallSubmitter<GetOrderTotal>());

            AssertOffersOnly<GetOrderTotal>(app, SubmitterKind.Call);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithAJobSubmitter_ListsTheJobWithoutImplyingThatItCanRun(bool recorderFirst)
        {
            await using var app = CreateApp(recorderFirst, builder => builder.AddMessageRecorder<ImportOrders>(), builder => builder.AddJobSubmitter<ImportOrders>());

            AssertOffersOnly<ImportOrders>(app, SubmitterKind.Job);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithAnEventSubmitter_ListsAndSubmitsTheEventOverHttp(bool recorderFirst)
        {
            await using var app = CreateApp(recorderFirst, builder => builder.AddMessageRecorder<OrderPlaced>(), builder => builder.AddEventSubmitter<OrderPlaced>());
            await app.StartAsync();
            using var client = app.GetTestClient();

            using var config = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/config"));
            using var submitters = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));
            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderPlaced), payload = new { orderId = 7 } });

            Assert.True(config.RootElement.GetProperty("hasSubmitters").GetBoolean());
            Assert.Equal("event", Assert.Single(submitters.RootElement.EnumerateArray()).GetProperty("kind").GetString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    public class RecorderOnly
    {
        [Fact]
        public async Task ReportsNoSubmittersAndAnswers404OverHttp()
        {
            await using var app = CreateApp(true, builder => builder.AddMessageRecorder<OrderPlaced>(), _ => { });
            await app.StartAsync();
            using var client = app.GetTestClient();

            using var config = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/config"));
            using var submitters = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));
            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderPlaced), payload = new { orderId = 7 } });

            Assert.False(config.RootElement.GetProperty("hasSubmitters").GetBoolean());
            Assert.Empty(submitters.RootElement.EnumerateArray());
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    private static WebApplication CreateApp(bool recorderFirst, Action<IFlowlyBuilder> addRecorder, Action<IFlowlyBuilder> addSubmitter)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddFlowlyDashboard();
        builder.AddFlowly(
            options => options.InstanceName = "dashboard",
            flowlyBuilder =>
            {
                flowlyBuilder.UseInMemory();

                foreach (var register in recorderFirst ? new[] { addRecorder, addSubmitter } : [addSubmitter, addRecorder])
                {
                    register(flowlyBuilder);
                }
            });

        var app = builder.Build();
        app.UseFlowlyDashboard();

        return app;
    }

    private static void AssertOffersOnly<TMessage>(WebApplication app, SubmitterKind submitterKind)
    {
        var submitter = Assert.Single(
            app.Services.GetRequiredService<SubmitterDispatcher>().Submitters,
            submitterInfo => !submitterInfo.QueueOrTopicName.StartsWith("flowlysys-"));

        Assert.Equal(typeof(TMessage), submitter.MessageType);
        Assert.Equal(submitterKind, submitter.Kind);
    }

    private record OrderPlaced(int OrderId);

    private record GetOrderTotal(int OrderId) : IReturns<OrderTotal>;

    private record OrderTotal(decimal Amount);

    private record ImportOrders(int OrderId) : IJobMessage
    {
        public string Description => "Import orders";

        public string JobTypeName => nameof(ImportOrders);
    }
}

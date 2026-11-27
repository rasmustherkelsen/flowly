using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Flowly.Dashboard.Tests.Fakes;
using Flowly.DeadLetters;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Flowly.Dashboard.Tests;

public class DashboardEndpointsTests
{
    public class GetDeadLetters
    {
        [Fact]
        public async Task WithoutDeadLetterTracking_Returns404()
        {
            using var client = CreateClient(null);

            var response = await client.GetAsync("/flowly/api/dead-letters");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task WithoutParameters_QueriesTheDefaultPageWithoutAnExtraCount()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.GetAsync("/flowly/api/dead-letters");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new DeadLetterQuery(), Assert.Single(deadLetterService.Queries));
            Assert.False(response.Headers.Contains(DashboardEndpoints.TotalCountHeader));
        }

        [Fact]
        public async Task WithStatusSkipAndTake_PassesThemToTheQueryAndRequestsTheTotal()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            await client.GetAsync("/flowly/api/dead-letters?status=requeued&skip=40&take=20");

            var deadLetterQuery = Assert.Single(deadLetterService.Queries);
            Assert.Equal(DeadLetterStatus.Requeued, deadLetterQuery.Status);
            Assert.Equal(40, deadLetterQuery.Skip);
            Assert.Equal(20, deadLetterQuery.Take);
            Assert.True(deadLetterQuery.IncludeTotalCount);
        }

        [Fact]
        public async Task WithEmptyStatus_DoesNotFilterOnStatus()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            await client.GetAsync("/flowly/api/dead-letters?status=&take=20");

            Assert.Null(Assert.Single(deadLetterService.Queries).Status);
        }

        [Fact]
        public async Task ReturnsTheTotalCountInAHeader()
        {
            var deadLetterService = new RecordingDeadLetterService { PageToReturn = new DeadLetterPage([new FakeDeadLetter { MessageId = "m1" }], 57) };
            using var client = CreateClient(deadLetterService);

            var response = await client.GetAsync("/flowly/api/dead-letters?take=1");

            Assert.Equal("57", Assert.Single(response.Headers.GetValues(DashboardEndpoints.TotalCountHeader)));
        }

        [Fact]
        public async Task ReturnsTheItemsAsAJsonArrayWithTheSameFieldsAsBefore()
        {
            var deadLetterService = new RecordingDeadLetterService
            {
                PageToReturn = new DeadLetterPage([new FakeDeadLetter { MessageId = "m1", QueueName = "orders", DeadLetterReason = "boom", Status = DeadLetterStatus.Requeued, RequeuedBy = "ops" }], null)
            };
            using var client = CreateClient(deadLetterService);

            var response = await client.GetAsync("/flowly/api/dead-letters");

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var deadLetter = Assert.Single(json.RootElement.EnumerateArray());
            Assert.Equal("m1", deadLetter.GetProperty("messageId").GetString());
            Assert.Equal("orders", deadLetter.GetProperty("queueName").GetString());
            Assert.Equal("boom", deadLetter.GetProperty("deadLetterReason").GetString());
            Assert.Equal("Requeued", deadLetter.GetProperty("status").GetString());
            Assert.Equal("ops", deadLetter.GetProperty("requeuedBy").GetString());
            Assert.Equal("{}", deadLetter.GetProperty("messageBody").GetString());
            Assert.Equal("{}", deadLetter.GetProperty("messageProperties").GetString());
            Assert.True(deadLetter.TryGetProperty("deadLetteredAt", out _));
        }

        [Fact]
        public async Task DoesNotLoadEveryDeadLetter()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            await client.GetAsync("/flowly/api/dead-letters?take=20");

            Assert.Equal(0, deadLetterService.GetDeadLettersCalls);
        }

        [Theory]
        [InlineData("status=Discarded")]
        [InlineData("skip=-1")]
        [InlineData("take=0")]
        [InlineData("take=1001")]
        public async Task WithAnInvalidParameter_Returns400WithoutQuerying(string queryString)
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.GetAsync($"/flowly/api/dead-letters?{queryString}");

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(deadLetterService.Queries);
        }
    }

    public class RequeueDeadLetter
    {
        [Fact]
        public async Task WithoutDeadLetterTracking_Returns404()
        {
            using var client = CreateClient(null);

            var response = await client.PostAsync("/flowly/api/dead-letters/m1/requeue", null);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task WithoutARequestBody_RequeuesTheStoredBody()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsync("/flowly/api/dead-letters/m1/requeue", null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(("m1", null, null), Assert.Single(deadLetterService.RequeueCalls));
        }

        [Fact]
        public async Task WithAnEmptyJsonObject_RequeuesTheStoredBody()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(("m1", null, null), Assert.Single(deadLetterService.RequeueCalls));
        }

        [Fact]
        public async Task WithAMessageBody_PassesItToTheService()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { messageBody = """{"amount":12}""" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(("m1", null, """{"amount":12}"""), Assert.Single(deadLetterService.RequeueCalls));
        }

        [Fact]
        public async Task WithAMalformedJsonBody_Returns400WithoutRequeuing()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsync("/flowly/api/dead-letters/m1/requeue", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Empty(deadLetterService.RequeueCalls);
        }

        [Fact]
        public async Task WhenTheReplacementIsRejected_Returns400WithTheReason()
        {
            var deadLetterService = new RecordingDeadLetterService { RequeueFailure = new InvalidReplacementMessageBodyException("The replacement message body must not be empty.") };
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { messageBody = "" });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("must not be empty", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task ForAnUnknownMessageId_Returns404()
        {
            var deadLetterService = new RecordingDeadLetterService { RequeueFailure = new KeyNotFoundException() };
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { messageBody = "{}" });

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task WithAnAuthenticatedUser_RecordsTheUserNameAsTheRequester()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService, AuthenticatedUser(new Claim(ClaimTypes.Name, "alice"), new Claim("sub", "subject-1")));

            await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { });

            Assert.Equal(("m1", "alice", null), Assert.Single(deadLetterService.RequeueCalls));
        }

        [Fact]
        public async Task WithAnAuthenticatedUserWithoutAName_RecordsTheSubjectAsTheRequester()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService, AuthenticatedUser(new Claim("sub", "subject-1")));

            await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { });

            Assert.Equal(("m1", "subject-1", null), Assert.Single(deadLetterService.RequeueCalls));
        }

        [Fact]
        public async Task WithALongUserName_CutsTheRequesterTo200Characters()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService, AuthenticatedUser(new Claim(ClaimTypes.Name, new string('a', 250))));

            await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { });

            Assert.Equal(new string('a', 200), Assert.Single(deadLetterService.RequeueCalls).RequeuedBy);
        }

        [Fact]
        public async Task WithAReplacementBodyAndANonJsonContentType_Returns415WithoutRequeuing()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsync("/flowly/api/dead-letters/m1/requeue", new StringContent("""{"messageBody":"{}"}""", System.Text.Encoding.UTF8, "text/plain"));

            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
            Assert.Empty(deadLetterService.RequeueCalls);
        }

        [Fact]
        public async Task ForAMessageThatIsNotPending_Returns409()
        {
            var deadLetterService = new RecordingDeadLetterService { RequeueFailure = new DeadLetterStatusConflictException("cannot be requeued") };
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { messageBody = "{}" });

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("cannot be requeued", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task ForAnInvalidOperationThatIsNotAStatusConflict_Returns400()
        {
            var deadLetterService = new RecordingDeadLetterService { RequeueFailure = new InvalidOperationException("cannot be requeued") };
            using var client = CreateClient(deadLetterService);

            var response = await client.PostAsJsonAsync("/flowly/api/dead-letters/m1/requeue", new { messageBody = "{}" });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("cannot be requeued", await response.Content.ReadAsStringAsync());
        }
    }

    public class DiscardDeadLetter
    {
        [Fact]
        public async Task WithoutDeadLetterTracking_Returns404()
        {
            using var client = CreateClient(null);

            var response = await client.DeleteAsync("/flowly/api/dead-letters/m1/discard");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task ForAPendingMessage_DiscardsItAndReturns200()
        {
            var deadLetterService = new RecordingDeadLetterService();
            using var client = CreateClient(deadLetterService);

            var response = await client.DeleteAsync("/flowly/api/dead-letters/m1/discard");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("m1", Assert.Single(deadLetterService.DiscardCalls));
        }

        [Fact]
        public async Task ForAnUnknownMessageId_Returns404()
        {
            var deadLetterService = new RecordingDeadLetterService { DiscardFailure = new KeyNotFoundException() };
            using var client = CreateClient(deadLetterService);

            var response = await client.DeleteAsync("/flowly/api/dead-letters/m1/discard");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task ForAMessageThatWasAlreadyRequeued_Returns409()
        {
            var deadLetterService = new RecordingDeadLetterService { DiscardFailure = new DeadLetterStatusConflictException("already requeued") };
            using var client = CreateClient(deadLetterService);

            var response = await client.DeleteAsync("/flowly/api/dead-letters/m1/discard");

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains("already requeued", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task ForAnInvalidOperationThatIsNotAStatusConflict_Returns400()
        {
            var deadLetterService = new RecordingDeadLetterService { DiscardFailure = new InvalidOperationException("storage unavailable") };
            using var client = CreateClient(deadLetterService);

            var response = await client.DeleteAsync("/flowly/api/dead-letters/m1/discard");

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("storage unavailable", await response.Content.ReadAsStringAsync());
        }
    }

    public class GetDeadLettersReplacementBody
    {
        [Fact]
        public async Task ReturnsTheReplacementMessageBodyNextToTheOriginal()
        {
            var deadLetterService = new RecordingDeadLetterService
            {
                PageToReturn = new DeadLetterPage([new FakeDeadLetter { MessageId = "m1", MessageBody = "original", Status = DeadLetterStatus.Requeued, ReplacementMessageBody = "corrected" }], null)
            };
            using var client = CreateClient(deadLetterService);

            var response = await client.GetAsync("/flowly/api/dead-letters");

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var deadLetter = Assert.Single(json.RootElement.EnumerateArray());
            Assert.Equal("original", deadLetter.GetProperty("messageBody").GetString());
            Assert.Equal("corrected", deadLetter.GetProperty("replacementMessageBody").GetString());
        }

        [Fact]
        public async Task ReturnsANullReplacementMessageBodyWhenTheBodyWasNotReplaced()
        {
            var deadLetterService = new RecordingDeadLetterService { PageToReturn = new DeadLetterPage([new FakeDeadLetter { MessageId = "m1" }], null) };
            using var client = CreateClient(deadLetterService);

            var response = await client.GetAsync("/flowly/api/dead-letters");

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Null, Assert.Single(json.RootElement.EnumerateArray()).GetProperty("replacementMessageBody").ValueKind);
        }
    }

    public class GetConfig
    {
        [Fact]
        public async Task WithoutSubmitters_ReportsNoSubmitters()
        {
            using var client = CreateClient(null);

            Assert.False(await HasSubmitters(client));
        }

        [Fact]
        public async Task WithOnlyStreamSubmitters_ReportsNoSubmitters()
        {
            using var client = CreateClientWithServices(services => AddSubmitter<OrderRecorded>(services, SubmitterKind.Stream));

            Assert.False(await HasSubmitters(client));
        }

        [Fact]
        public async Task WithOnlyInternalSubmitters_ReportsNoSubmitters()
        {
            using var client = CreateClientWithServices(services => AddSubmitter<InternalMessage>(services, SubmitterKind.Message));

            Assert.False(await HasSubmitters(client));
        }

        [Fact]
        public async Task WithAMessageWhoseQueueNameLooksInternal_ReportsSubmitters()
        {
            using var client = CreateClientWithServices(services => AddSubmitters(
                services,
                new DeferredSubmitterRegistration(typeof(OrderMessage), "flowlysys-orders", SubmitterKind.Message)));

            Assert.True(await HasSubmitters(client));
        }

        [Theory]
        [InlineData(SubmitterKind.Message)]
        [InlineData(SubmitterKind.Event)]
        [InlineData(SubmitterKind.Call)]
        [InlineData(SubmitterKind.Job)]
        public async Task WithAStreamSubmitterAndAnotherKind_ReportsSubmitters(SubmitterKind submitterKind)
        {
            using var client = CreateClientWithServices(services => AddSubmitters(
                services,
                new DeferredSubmitterRegistration(typeof(OrderRecorded), "order-recorded", SubmitterKind.Stream),
                new DeferredSubmitterRegistration(typeof(OrderMessage), "orders", submitterKind)));

            Assert.True(await HasSubmitters(client));
        }

        private static async Task<bool> HasSubmitters(HttpClient client)
        {
            using var json = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/config"));

            return json.RootElement.GetProperty("hasSubmitters").GetBoolean();
        }
    }

    public class GetSubmitters
    {
        [Fact]
        public async Task WithOnlyStreamSubmitters_ReturnsAnEmptyList()
        {
            using var client = CreateClientWithServices(services => AddSubmitter<OrderRecorded>(services, SubmitterKind.Stream));

            using var json = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));

            Assert.Empty(json.RootElement.EnumerateArray());
        }

        [Fact]
        public async Task WithAStreamAndAMessageSubmitter_ReturnsOnlyTheMessageSubmitter()
        {
            using var client = CreateClientWithServices(services => AddSubmitters(
                services,
                new DeferredSubmitterRegistration(typeof(OrderRecorded), "order-recorded", SubmitterKind.Stream),
                new DeferredSubmitterRegistration(typeof(OrderMessage), "orders", SubmitterKind.Message)));

            using var json = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));

            var submitter = Assert.Single(json.RootElement.EnumerateArray());
            Assert.Equal(nameof(OrderMessage), submitter.GetProperty("typeName").GetString());
            Assert.Equal("message", submitter.GetProperty("kind").GetString());
        }

        [Fact]
        public async Task WithOnlyInternalSubmitters_ReturnsAnEmptyList()
        {
            using var client = CreateClientWithServices(services => AddSubmitter<InternalMessage>(services, SubmitterKind.Message));

            using var json = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));

            Assert.Empty(json.RootElement.EnumerateArray());
        }

        [Fact]
        public async Task WithAMessageWhoseQueueNameLooksInternal_ReturnsIt()
        {
            using var client = CreateClientWithServices(services => AddSubmitters(
                services,
                new DeferredSubmitterRegistration(typeof(OrderMessage), "flowlysys-orders", SubmitterKind.Message)));

            using var json = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));

            Assert.Equal(nameof(OrderMessage), Assert.Single(json.RootElement.EnumerateArray()).GetProperty("typeName").GetString());
        }
    }

    public class PostSubmit
    {
        [Fact]
        public async Task ForARegisteredMessage_SendsItAndReturns200()
        {
            var messageSender = new RecordingMessageSender();
            using var client = CreateClientWithServices(services => AddSubmitter<OrderMessage>(services, SubmitterKind.Message).AddSingleton<IMessageSender>(messageSender));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderMessage), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new OrderMessage(7), Assert.Single(messageSender.Submissions).Message);
        }

        [Fact]
        public async Task WithACount_SendsTheMessageThatManyTimes()
        {
            var messageSender = new RecordingMessageSender();
            using var client = CreateClientWithServices(services => AddSubmitter<OrderMessage>(services, SubmitterKind.Message).AddSingleton<IMessageSender>(messageSender));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderMessage), payload = new { orderId = 7 }, count = 3 });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(3, messageSender.Submissions.Count);
        }

        [Fact]
        public async Task ForACall_ReturnsTheSerializedReturnValue()
        {
            var messageCaller = new RecordingMessageCaller { OnCall = () => Task.FromResult<object?>(new OrderTotal(12.5m)) };
            using var client = CreateClientWithServices(services => AddSubmitter<GetOrderTotal>(services, SubmitterKind.Call).AddSingleton<IMessageCaller>(messageCaller));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(GetOrderTotal), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("""{"amount":12.5}""", await response.Content.ReadFromJsonAsync<string>());
        }

        [Fact]
        public async Task ForAnUnknownType_Returns404()
        {
            using var client = CreateClient(null);

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = "Unknown", payload = new { } });

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task ForAStreamSubmitter_Returns404WithTheNoSubmitterRegisteredMessage()
        {
            using var client = CreateClientWithServices(services => AddSubmitter<OrderRecorded>(services, SubmitterKind.Stream));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderRecorded), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal($"No submitter registered for type '{nameof(OrderRecorded)}'.", await response.Content.ReadFromJsonAsync<string>());
        }

        [Fact]
        public async Task ForAMessageSharingItsTypeNameWithAStreamSubmitterRegisteredFirst_SendsTheMessage()
        {
            var messageSender = new RecordingMessageSender();
            using var client = CreateClientWithServices(services => AddSubmitters(
                services,
                new DeferredSubmitterRegistration(typeof(StreamContracts.OrderMessage), "order-stream", SubmitterKind.Stream),
                new DeferredSubmitterRegistration(typeof(OrderMessage), "orders", SubmitterKind.Message)).AddSingleton<IMessageSender>(messageSender));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderMessage), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new OrderMessage(7), Assert.Single(messageSender.Submissions).Message);
        }

        [Fact]
        public async Task WhenTheCallerThrowsOperationCanceledSynchronously_Returns408()
        {
            var messageCaller = new RecordingMessageCaller { OnCall = () => throw new OperationCanceledException() };
            using var client = CreateClientWithServices(services => AddSubmitter<GetOrderTotal>(services, SubmitterKind.Call).AddSingleton<IMessageCaller>(messageCaller));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(GetOrderTotal), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.RequestTimeout, response.StatusCode);
        }

        [Fact]
        public async Task WhenTheSenderThrowsSynchronously_Returns400WithTheOriginalMessage()
        {
            var messageSender = new RecordingMessageSender { OnSend = () => throw new InvalidOperationException("broker unavailable") };
            using var client = CreateClientWithServices(services => AddSubmitter<OrderMessage>(services, SubmitterKind.Message).AddSingleton<IMessageSender>(messageSender));

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(OrderMessage), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("broker unavailable", await response.Content.ReadFromJsonAsync<string>());
        }
    }

    private static IServiceCollection AddSubmitter<TMessage>(IServiceCollection services, SubmitterKind submitterKind)
        => AddSubmitters(services, new DeferredSubmitterRegistration(typeof(TMessage), "orders", submitterKind));

    private static IServiceCollection AddSubmitters(IServiceCollection services, params DeferredSubmitterRegistration[] deferredSubmitterRegistrations)
    {
        var flowlySubmitterManifest = new FlowlySubmitterManifest();

        foreach (var deferredSubmitterRegistration in deferredSubmitterRegistrations)
        {
            flowlySubmitterManifest.Add(deferredSubmitterRegistration);
        }

        return services.AddSingleton(flowlySubmitterManifest);
    }

    private record OrderMessage(int OrderId);

    private record OrderRecorded(int OrderId);

    private record InternalMessage(int OrderId) : IFlowlySystemMessage;

    private static class StreamContracts
    {
        internal record OrderMessage(int OrderId);
    }

    private record GetOrderTotal(int OrderId) : IReturns<OrderTotal>;

    private record OrderTotal(decimal Amount);

    private static ClaimsPrincipal AuthenticatedUser(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));

    private static HttpClient CreateClient(RecordingDeadLetterService? deadLetterService, ClaimsPrincipal? user = null)
        => CreateClientWithServices(
            services =>
            {
                if (deadLetterService is not null)
                {
                    services.AddSingleton<IDeadLetterService>(deadLetterService);
                }
            },
            user);

    private static HttpClient CreateClientWithServices(Action<IServiceCollection> configureServices, ClaimsPrincipal? user = null)
    {
        var host = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddLogging();
                    services.AddRouting();
                    services.AddFlowlyDashboard();
                    configureServices(services);
                });
                webHost.Configure(app =>
                {
                    if (user is not null)
                    {
                        app.Use((httpContext, next) =>
                        {
                            httpContext.User = user;

                            return next(httpContext);
                        });
                    }

                    app.UseFlowlyDashboard();
                });
            })
            .Start();

        return host.GetTestServer().CreateClient();
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Flowly.Dashboard.Tests.Fakes;
using Flowly.Dashboard.Tests.Helpers;
using Flowly.Jobs;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Dashboard.Tests;

public class InternalSubmitterTests
{
    public class Submitters
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithAJobSubmitter_IncludesOnlyTheJob(bool dotCase)
        {
            await using var app = CreateApp(dotCase, builder => builder.AddJobSubmitter<ImportOrders>());

            Assert.Equal(typeof(ImportOrders), Assert.Single(GetDispatcher(app).Submitters).MessageType);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithAJobHandler_IsEmpty(bool dotCase)
        {
            await using var app = CreateApp(dotCase, builder => builder.AddJobHandler<ImportOrders, ImportOrdersHandler>());

            Assert.NotEmpty(app.Services.GetRequiredService<FlowlySubmitterManifest>().Submitters);
            Assert.Empty(GetDispatcher(app).Submitters);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithARecurringJob_IsEmpty(bool dotCase)
        {
            await using var app = CreateApp(dotCase, builder => builder.AddRecurringJob<NightlyImport>());

            Assert.NotEmpty(app.Services.GetRequiredService<FlowlySubmitterManifest>().Submitters);
            Assert.Empty(GetDispatcher(app).Submitters);
        }
    }

    public class Dispatch
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ForEveryInternalType_ThrowsKeyNotFoundException(bool dotCase)
        {
            await using var app = CreateApp(dotCase, builder => builder.AddJobSubmitter<ImportOrders>().AddRecurringJob<NightlyImport>());
            var internalTypeNames = InternalTypeNames(app);

            Assert.NotEmpty(internalTypeNames);
            foreach (var internalTypeName in internalTypeNames)
            {
                await Assert.ThrowsAsync<KeyNotFoundException>(() => GetDispatcher(app).Dispatch(internalTypeName, "{}", app.Services, CancellationToken.None));
            }
        }
    }

    public class OverHttp
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithAJobSubmitter_ListsOnlyTheJobAndAnswers404ForInternalTypes(bool dotCase)
        {
            await using var app = CreateApp(dotCase, builder => builder.AddJobSubmitter<ImportOrders>());
            await app.StartAsync();
            using var client = app.GetTestClient();
            var internalTypeNames = InternalTypeNames(app);

            using var submitters = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));

            Assert.Equal(nameof(ImportOrders), Assert.Single(submitters.RootElement.EnumerateArray()).GetProperty("typeName").GetString());
            Assert.NotEmpty(internalTypeNames);
            foreach (var internalTypeName in internalTypeNames)
            {
                var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = internalTypeName, payload = new { } });

                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.Equal($"No submitter registered for type '{internalTypeName}'.", await response.Content.ReadFromJsonAsync<string>());
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WithOnlyAJobHandler_ReportsNoSubmitters(bool dotCase)
        {
            await using var app = CreateApp(dotCase, builder => builder.AddJobHandler<ImportOrders, ImportOrdersHandler>());
            await app.StartAsync();
            using var client = app.GetTestClient();

            using var config = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/config"));
            using var submitters = JsonDocument.Parse(await client.GetStringAsync("/flowly/api/submitters"));

            Assert.False(config.RootElement.GetProperty("hasSubmitters").GetBoolean());
            Assert.Empty(submitters.RootElement.EnumerateArray());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TriggeringARecurringJob_SendsTheStartMessageForThatJob(bool dotCase)
        {
            var messageSender = new RecordingMessageSender();
            var jobId = Guid.NewGuid();
            await using var app = CreateApp(dotCase, builder => builder.AddJobSubmitter<ImportOrders>(), services => services.AddSingleton<IMessageSender>(messageSender));
            await app.StartAsync();
            using var client = app.GetTestClient();

            var response = await client.PostAsync($"/flowly/api/recurring-jobs/{jobId}/trigger", null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var submission = Assert.Single(messageSender.Submissions);
            Assert.Equal("FlowlysysStartRecurringJobMessage", submission.MessageType.Name);
            Assert.Equal(jobId, submission.MessageType.GetProperty("JobId")!.GetValue(submission.Message));
        }
    }

    public class SubmittingAJob
    {
        [Fact]
        public async Task WithASubmitterIdentityProvider_RecordsItsSubmitterForEveryJob()
        {
            var messageSender = new RecordingMessageSender();
            var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "oid-1"), new Claim(ClaimTypes.Name, "Alice Smith")], "test"));
            await using var app = CreateApp(
                false,
                builder => builder.AddJobSubmitter<ImportOrders>().AddJobSubmitterIdentity(_ => user),
                services => services.AddSingleton<IMessageSender>(messageSender));
            await app.StartAsync();
            using var client = app.GetTestClient();

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(ImportOrders), payload = new { orderId = 7 }, count = 3 });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var createdJobSubmitters = CreatedJobSubmitters(messageSender);
            Assert.Equal(3, createdJobSubmitters.Length);
            Assert.All(createdJobSubmitters, submittedBy => Assert.Equal("oid-1", submittedBy));
        }

        [Fact]
        public async Task WithoutASubmitterIdentityProvider_RecordsNoSubmitter()
        {
            var messageSender = new RecordingMessageSender();
            await using var app = CreateApp(false, builder => builder.AddJobSubmitter<ImportOrders>(), services => services.AddSingleton<IMessageSender>(messageSender));
            await app.StartAsync();
            using var client = app.GetTestClient();

            var response = await client.PostAsJsonAsync("/flowly/api/submit", new { type = nameof(ImportOrders), payload = new { orderId = 7 } });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Null(Assert.Single(CreatedJobSubmitters(messageSender)));
        }

        private static string?[] CreatedJobSubmitters(RecordingMessageSender messageSender)
            => messageSender.Submissions
                .Where(submission => submission.MessageType.Name == "FlowlysysCreateJobStateMessage")
                .Select(submission => (string?)submission.MessageType.GetProperty("SubmittedBy")!.GetValue(submission.Message))
                .ToArray();
    }

    private static WebApplication CreateApp(bool dotCase, Action<IFlowlyBuilder> configure, Action<IServiceCollection>? configureServices = null)
        => DashboardTestApp.Create(
            configure,
            options =>
            {
                if (dotCase)
                {
                    options.WithTopologyNameResolver<DotCaseTopologyNameResolver>();
                }
            },
            configureServices);

    private static SubmitterDispatcher GetDispatcher(WebApplication app) => app.Services.GetRequiredService<SubmitterDispatcher>();

    private static string[] InternalTypeNames(WebApplication app)
        => app.Services.GetRequiredService<FlowlySubmitterManifest>().Submitters
            .Where(submitter => submitter.MessageType.Assembly != typeof(InternalSubmitterTests).Assembly)
            .Select(submitter => submitter.MessageType.Name)
            .ToArray();

    private record ImportOrders(int OrderId) : IJobMessage
    {
        public string Description => "Import orders";

        public string JobTypeName => nameof(ImportOrders);
    }

    private sealed class ImportOrdersHandler : JobHandler<ImportOrders>
    {
        public override Task Handle(IJobMessageContext<ImportOrders> messageContext) => Task.CompletedTask;
    }

    [RecurringJob("Nightly import", "0 2 * * *")]
    private sealed class NightlyImport : RecurringJobHandler
    {
        public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

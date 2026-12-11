using System.Diagnostics;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Repositories;
using Flowly.Jobs.Senders;
using Flowly.Jobs.Tests.Fakes;
using Flowly.Jobs.Tests.Telemetry;
using Flowly.MessageInfrastructure.Senders;
using Flowly.MessageInfrastructure.SendSteps;
using Flowly.MessageInfrastructure.Telemetry;
using Flowly.Transport;
using Microsoft.Extensions.DependencyInjection;
using Flowly.Tests.Fakes;
using Flowly.Jobs.Telemetry;

namespace Flowly.Jobs.Tests.Senders;

public class JobSubmitterTests
{
    public class SubmitJob
    {
        [Fact]
        public async Task ReturnsNewlyGeneratedJobIdWithNonEmptyGuid()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(fakeMessageBusClient);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(fakeMessageBusClientRegistry, "some-job-queue", "primary", fakeMessageSender, new NullSubmitterInstrumentation(), SendStepRunner.None);

            var jobId = await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.NotEqual(Guid.Empty, jobId.InnerId);
        }

        [Fact]
        public async Task SendsCreateJobStateMessageWithJobTypeNameAndDescription()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(fakeMessageBusClient);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(fakeMessageBusClientRegistry, "some-job-queue", "primary", fakeMessageSender, new NullSubmitterInstrumentation(), SendStepRunner.None);

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            Assert.Equal("SomeJob", createJobState.JobTypeName);
            Assert.Equal("some description", createJobState.Description);
        }

        [Fact]
        public async Task SendsMessageToConfiguredQueueOnConfiguredProviderClient()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(fakeMessageBusClient);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(fakeMessageBusClientRegistry, "some-job-queue", "primary", fakeMessageSender, new NullSubmitterInstrumentation(), SendStepRunner.None);
            var message = new SomeJobMessage();

            await jobSubmitter.SubmitJob(message);

            var sender = fakeMessageBusClient.GetSender("some-job-queue");
            var (sentMessage, _) = Assert.Single(sender.SentMessages);
            Assert.Same(message, sentMessage);
        }

        [Fact]
        public async Task MessagePropertiesContainJobIdAsMessageId()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(fakeMessageBusClient);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(fakeMessageBusClientRegistry, "some-job-queue", "primary", fakeMessageSender, new NullSubmitterInstrumentation(), SendStepRunner.None);

            var jobId = await jobSubmitter.SubmitJob(new SomeJobMessage());

            var sender = fakeMessageBusClient.GetSender("some-job-queue");
            var (_, properties) = sender.SentMessages[0];
            Assert.Equal(jobId.InnerId.ToString(), properties.MessageId);
        }

        [Fact]
        public async Task SendsJobMessageWithCustomProperties()
        {
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(fakeMessageBusClient);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(
                fakeMessageBusClientRegistry,
                "some-job-queue",
                "primary",
                new FakeMessageSender(),
                new NullSubmitterInstrumentation(),
                SendStepRunner.None);

            await jobSubmitter.SubmitJob(new SomeJobMessage(), customProperties: new Dictionary<string, string> { ["tenant"] = "contoso" });

            var (_, properties) = fakeMessageBusClient.GetSender("some-job-queue").SentMessages[0];
            Assert.Equal("contoso", properties.CustomProperties["tenant"]);
        }

        [Fact]
        public async Task WithReservedCustomPropertyKey_ThrowsArgumentExceptionBeforeCreatingJobState()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(new FakeMessageBusClient());
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(fakeMessageBusClientRegistry, "some-job-queue", "primary", fakeMessageSender, new NullSubmitterInstrumentation(), SendStepRunner.None);

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(
                new SomeJobMessage(),
                customProperties: new Dictionary<string, string> { ["flowly-x"] = "1" }));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Fact]
        public async Task WithJobSubmitOptions_SendsSubmitterAndCorrelationIdOnJobMessageAndCreateJobState()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, fakeMessageBusClient);

            await jobSubmitter.SubmitJob(
                new SomeJobMessage(),
                new JobSubmitOptions { SubmittedBy = "user-1", CorrelationId = "batch-1", CustomProperties = new Dictionary<string, string> { ["tenant"] = "contoso" } });

            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            var (_, properties) = Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages);
            Assert.Equal("user-1", createJobState.SubmittedBy);
            Assert.Equal("batch-1", createJobState.CorrelationId);
            Assert.Equal("user-1", properties.SubmittedBy);
            Assert.Equal("batch-1", properties.CorrelationId);
            Assert.Equal("contoso", properties.CustomProperties["tenant"]);
        }

        [Fact]
        public async Task WithoutSubmitterOrCorrelationId_SendsNeither()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, fakeMessageBusClient);

            await jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions());

            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            var (_, properties) = Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages);
            Assert.Null(createJobState.SubmittedBy);
            Assert.Null(createJobState.CorrelationId);
            Assert.Null(properties.SubmittedBy);
            Assert.Equal(string.Empty, properties.CorrelationId);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("batch\u00e9")]
        [InlineData("batch\n1")]
        public async Task WithInvalidCorrelationId_ThrowsArgumentExceptionBeforeSending(string correlationId)
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, fakeMessageBusClient);

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { CorrelationId = correlationId }));

            Assert.Empty(fakeMessageSender.SentMessages);
            Assert.Empty(fakeMessageBusClient.CreatedSenders);
        }

        [Fact]
        public async Task WithCorrelationIdOfMaximumLength_SendsItUnchanged()
        {
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(new FakeMessageSender(), fakeMessageBusClient);
            var correlationId = new string('a', JobSubmitOptions.CorrelationIdMaxLength);

            await jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { CorrelationId = correlationId });

            Assert.Equal(correlationId, Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages).Properties.CorrelationId);
        }

        [Fact]
        public async Task WithTooLongCorrelationId_ThrowsArgumentException()
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient());

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(
                new SomeJobMessage(),
                new JobSubmitOptions { CorrelationId = new string('a', JobSubmitOptions.CorrelationIdMaxLength + 1) }));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public async Task WithBlankSubmittedBy_ThrowsArgumentException(string submittedBy)
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient());

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { SubmittedBy = submittedBy }));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Fact]
        public async Task WithTooLongSubmittedBy_ThrowsArgumentException()
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient());

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(
                new SomeJobMessage(),
                new JobSubmitOptions { SubmittedBy = new string('u', JobSubmitOptions.SubmittedByMaxLength + 1) }));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Fact]
        public async Task WithControlCharacterInSubmittedBy_ThrowsArgumentException()
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient());

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { SubmittedBy = "user\01" }));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Theory]
        [InlineData("flowly-x")]
        [InlineData("traceparent")]
        public async Task WithReservedKeyInJobSubmitOptionsCustomProperties_ThrowsArgumentException(string key)
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient());

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(
                new SomeJobMessage(),
                new JobSubmitOptions { CustomProperties = new Dictionary<string, string> { [key] = "1" } }));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Fact]
        public async Task WithNonAsciiSubmittedBy_SendsItUnchanged()
        {
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(new FakeMessageSender(), fakeMessageBusClient);

            await jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { SubmittedBy = "jörgen" });

            Assert.Equal("jörgen", Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages).Properties.SubmittedBy);
        }

        [Fact]
        public async Task WithNullJobSubmitOptions_ThrowsArgumentNullException()
        {
            var jobSubmitter = CreateSubmitter(new FakeMessageSender(), new FakeMessageBusClient());

            await Assert.ThrowsAsync<ArgumentNullException>(() => jobSubmitter.SubmitJob(new SomeJobMessage(), (JobSubmitOptions)null!));
        }

        [Fact]
        public async Task WithIdentityProviderAndNoSubmittedBy_SendsTheProvidedSubmitter()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, fakeMessageBusClient, new FixedIdentityProvider("provided-user"));

            await jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { CorrelationId = "batch-1" });

            Assert.Equal("provided-user", Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages)).SubmittedBy);
            Assert.Equal("provided-user", Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages).Properties.SubmittedBy);
        }

        [Fact]
        public async Task WithIdentityProviderAndOverloadWithoutOptions_SendsTheProvidedSubmitter()
        {
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateSubmitter(new FakeMessageSender(), fakeMessageBusClient, new FixedIdentityProvider("provided-user"));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal("provided-user", Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages).Properties.SubmittedBy);
        }

        [Fact]
        public async Task WithIdentityProviderAndExplicitSubmittedBy_ExplicitValueWinsAndProviderIsNotCalled()
        {
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fixedIdentityProvider = new FixedIdentityProvider("provided-user");
            var jobSubmitter = CreateSubmitter(new FakeMessageSender(), fakeMessageBusClient, fixedIdentityProvider);

            await jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { SubmittedBy = "explicit-user" });

            Assert.Equal("explicit-user", Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages).Properties.SubmittedBy);
            Assert.Equal(0, fixedIdentityProvider.Calls);
        }

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("user\n1")]
        public async Task WithIdentityProviderReturningInvalidSubmitter_ThrowsInvalidOperationExceptionBeforeSending(string submittedBy)
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient(), new FixedIdentityProvider(submittedBy));

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Fact]
        public async Task WithIdentityProviderReturningTooLongSubmitter_ThrowsInvalidOperationException()
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateSubmitter(fakeMessageSender, new FakeMessageBusClient(), new FixedIdentityProvider(new string('u', JobSubmitOptions.SubmittedByMaxLength + 1)));

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Empty(fakeMessageSender.SentMessages);
        }

        [Fact]
        public void ReadsTheIdentityProviderSynchronouslyBeforeReturning()
        {
            var fixedIdentityProvider = new FixedIdentityProvider("provided-user");
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(
                new FakeMessageBusClientRegistry(new FakeMessageBusClient()),
                "some-job-queue",
                "primary",
                new NeverCompletingMessageSender(),
                new NullSubmitterInstrumentation(),
                SendStepRunner.None,
                identityProvider: fixedIdentityProvider);

            var submission = jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.False(submission.IsCompleted);
            Assert.Equal(1, fixedIdentityProvider.Calls);
        }

        [Fact]
        public async Task CreateJobStateCarriesSameJobIdAsSubmittedMessage()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeMessageBusClientRegistry = new FakeMessageBusClientRegistry(fakeMessageBusClient);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(fakeMessageBusClientRegistry, "some-job-queue", "primary", fakeMessageSender, new NullSubmitterInstrumentation(), SendStepRunner.None);

            var jobId = await jobSubmitter.SubmitJob(new SomeJobMessage());

            var createJobState = (FlowlysysCreateJobStateMessage)fakeMessageSender.SentMessages[0];
            Assert.Equal(jobId, createJobState.JobId);
        }

        [Fact]
        public async Task StartsSendingWithQueueNameMessagingSystemAndJobIdAsMessageId()
        {
            var fakeSubmitterInstrumentation = new FakeSubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(fakeSubmitterInstrumentation, new FakeMessageBusClient());

            var jobId = await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal(("some-job-queue", "fake", jobId.InnerId.ToString()), Assert.Single(fakeSubmitterInstrumentation.Started));
        }

        [Fact]
        public async Task WhenSent_RecordsSentForTheJobQueue()
        {
            var fakeSubmitterInstrumentation = new FakeSubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(fakeSubmitterInstrumentation, new FakeMessageBusClient());

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal("some-job-queue", Assert.Single(fakeSubmitterInstrumentation.Sent).QueueName);
            Assert.Empty(fakeSubmitterInstrumentation.Failed);
        }

        [Fact]
        public async Task WhenSenderThrows_RecordsFailedAndRethrowsTheSameException()
        {
            var expected = new InvalidOperationException("boom");
            var fakeSubmitterInstrumentation = new FakeSubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(fakeSubmitterInstrumentation, new FakeMessageBusClient(new CallbackSender(() => throw expected)));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Same(expected, exception);
            Assert.Equal("some-job-queue", Assert.Single(fakeSubmitterInstrumentation.Failed));
            Assert.Empty(fakeSubmitterInstrumentation.Sent);
        }

        [Fact]
        public async Task RecordsTheDurationOfTheJobMessageSendOnly()
        {
            var createJobStateSentAt = 0L;
            var fakeSubmitterInstrumentation = new FakeSubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                fakeSubmitterInstrumentation,
                new FakeMessageBusClient(new CallbackSender(() => SpinFor(TimeSpan.FromMilliseconds(5)))),
                new CallbackMessageSender(() =>
                {
                    SpinFor(TimeSpan.FromMilliseconds(50));
                    createJobStateSentAt = Stopwatch.GetTimestamp();
                }));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.InRange(Assert.Single(fakeSubmitterInstrumentation.Sent).DurationMs, 5, Stopwatch.GetElapsedTime(createJobStateSentAt).TotalMilliseconds);
        }

        [Fact]
        public async Task WhenCreateJobStateMessageCannotBeSent_RecordsFailedAndRethrowsTheSameExceptionWithoutSendingTheJob()
        {
            var expected = new InvalidOperationException("boom");
            var fakeMessageBusClient = new FakeMessageBusClient();
            var fakeSubmitterInstrumentation = new FakeSubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(fakeSubmitterInstrumentation, fakeMessageBusClient, new CallbackMessageSender(() => throw expected));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Same(expected, exception);
            Assert.Equal("some-job-queue", Assert.Single(fakeSubmitterInstrumentation.Failed));
            Assert.Empty(fakeSubmitterInstrumentation.Sent);
            Assert.Empty(fakeMessageBusClient.CreatedSenders);
        }

        [Fact]
        public async Task WhenTheBusSenderCannotBeCreated_RecordsFailedAndRethrowsTheSameException()
        {
            var expected = new InvalidOperationException("boom");
            var fakeSubmitterInstrumentation = new FakeSubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                fakeSubmitterInstrumentation,
                new FakeMessageBusClient { FailureToThrowOnCreateMessageBusSender = expected });

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Same(expected, exception);
            Assert.Equal("some-job-queue", Assert.Single(fakeSubmitterInstrumentation.Failed));
            Assert.Empty(fakeSubmitterInstrumentation.Sent);
        }

        [Fact]
        public async Task WhenTheJobMessageCannotBeSent_ReportsTheJobFailedIfCreatedAndRethrows()
        {
            var expected = new InvalidOperationException("boom");
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(new NullSubmitterInstrumentation(), new FakeMessageBusClient(new CallbackSender(() => throw expected)), fakeMessageSender);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Same(expected, exception);
            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(fakeMessageSender.SentMessages[0]);
            var failed = Assert.IsType<FlowlysysJobFailedMessage>(fakeMessageSender.SentMessages[1]);
            Assert.Equal(createJobState.JobId, failed.JobId);
            Assert.Equal($"{JobStateRepository.JobMessageNotSentFaultReason}: boom", failed.FaultReason);
            Assert.Equal(JobFailureKinds.SendFailed, failed.FailureKind);
            Assert.True(failed.OnlyIfCreated);
        }

        [Fact]
        public async Task WhenTheJobMessageAndTheFailureReportCannotBeSent_RethrowsTheJobMessageException()
        {
            var expected = new InvalidOperationException("boom");
            var createJobStateSent = false;
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                new NullSubmitterInstrumentation(),
                new FakeMessageBusClient(new CallbackSender(() => throw expected)),
                new CallbackMessageSender(() =>
                {
                    if (createJobStateSent)
                        throw new InvalidOperationException("broker down");

                    createJobStateSent = true;
                }));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Same(expected, exception);
        }

        [Fact]
        public async Task WithoutJobStartTimeoutAttribute_SetsStartDeadlineOneDayAheadOnJobStateAndJobMessage()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(new NullSubmitterInstrumentation(), fakeMessageBusClient, fakeMessageSender);
            var before = DateTimeOffset.UtcNow;

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            var (_, properties) = Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages);
            Assert.NotNull(createJobState.StartBefore);
            Assert.Equal(createJobState.StartBefore, properties.StartBefore);
            Assert.InRange(createJobState.StartBefore.Value, before.AddDays(1), DateTimeOffset.UtcNow.AddDays(1));
        }

        [Fact]
        public async Task WithJobStartTimeoutAttribute_SetsStartDeadlineFromTheAttribute()
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = CreateInstrumentedSubmitter<ShortStartTimeoutJobMessage>(new NullSubmitterInstrumentation(), new FakeMessageBusClient(), fakeMessageSender);
            var before = DateTimeOffset.UtcNow;

            await jobSubmitter.SubmitJob(new ShortStartTimeoutJobMessage());

            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            Assert.InRange(createJobState.StartBefore!.Value, before.AddHours(2), DateTimeOffset.UtcNow.AddHours(2));
        }

        private static JobSubmitter<SomeJobMessage> CreateSubmitter(
            FakeMessageSender fakeMessageSender,
            FakeMessageBusClient fakeMessageBusClient,
            IJobSubmitterIdentityProvider? identityProvider = null)
            => new(
                new FakeMessageBusClientRegistry(fakeMessageBusClient),
                "some-job-queue",
                "primary",
                fakeMessageSender,
                new NullSubmitterInstrumentation(),
                SendStepRunner.None,
                identityProvider: identityProvider);

        private static void SpinFor(TimeSpan duration)
        {
            var startedAt = Stopwatch.GetTimestamp();
            SpinWait.SpinUntil(() => Stopwatch.GetElapsedTime(startedAt) >= duration);
        }
    }

    [Collection(TelemetryTestCollection.Name)]
    public class WithTelemetry
    {
        [Fact]
        public async Task StartsProducerSpanWithMessagingAttributes()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(submitterInstrumentation, new FakeMessageBusClient());

            var jobId = await jobSubmitter.SubmitJob(new SomeJobMessage());

            var activity = Assert.Single(activities);
            Assert.Equal("flowly.send some-job-queue", activity.DisplayName);
            Assert.Equal(ActivityKind.Producer, activity.Kind);
            Assert.Equal("fake", activity.GetTagItem(FlowlyInstrumentationConstants.MessagingSystem));
            Assert.Equal("some-job-queue", activity.GetTagItem(FlowlyInstrumentationConstants.MessagingDestinationName));
            Assert.Equal("publish", activity.GetTagItem(FlowlyInstrumentationConstants.MessagingOperationType));
            Assert.Equal(jobId.InnerId.ToString(), activity.GetTagItem(FlowlyInstrumentationConstants.MessagingMessageId));
            Assert.Equal("success", activity.GetTagItem("outcome"));
        }

        [Fact]
        public async Task WithTagsProviderMessage_SetsCustomTagsOnTheProducerSpan()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<TaggedJobMessage>(submitterInstrumentation, new FakeMessageBusClient());

            await jobSubmitter.SubmitJob(new TaggedJobMessage("order-123"));

            Assert.Equal("order-123", Assert.Single(activities).GetTagItem("order.id"));
        }

        [Fact]
        public async Task WithPlainMessage_SetsNoCustomTags()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(submitterInstrumentation, new FakeMessageBusClient());

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal(
                [
                    FlowlyInstrumentationConstants.MessagingDestinationName,
                    FlowlyInstrumentationConstants.MessagingMessageId,
                    FlowlyInstrumentationConstants.MessagingOperationType,
                    FlowlyInstrumentationConstants.MessagingSystem,
                    "outcome",
                ],
                Assert.Single(activities).TagObjects.Select(tag => tag.Key).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task TransportSeesTheProducerSpanAsCurrentActivityWhileSending()
        {
            var activities = new List<Activity>();
            Activity? currentWhileSending = null;
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(new CallbackSender(() => currentWhileSending = Activity.Current)));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Same(Assert.Single(activities), currentWhileSending);
        }

        [Fact]
        public async Task CreateJobStateMessageSpanIsAChildOfTheProducerSpanWithoutItsCustomTags()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var callerActivity = StartCallerActivity();
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateSubmitterSendingJobState(submitterInstrumentation);

            await jobSubmitter.SubmitJob(new TaggedJobMessage("order-123"));

            var (createJobStateSpan, jobSpan) = SpansOf(activities);
            Assert.Equal(callerActivity.SpanId, jobSpan.ParentSpanId);
            Assert.Equal(jobSpan.SpanId, createJobStateSpan.ParentSpanId);
            Assert.Equal("order-123", jobSpan.GetTagItem("order.id"));
            Assert.Null(createJobStateSpan.GetTagItem("order.id"));
        }

        [Fact]
        public async Task WithoutACallerActivity_BothSpansAreInOneTrace()
        {
            Activity.Current = null;
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateSubmitterSendingJobState(submitterInstrumentation);

            await jobSubmitter.SubmitJob(new TaggedJobMessage("order-123"));

            var (createJobStateSpan, jobSpan) = SpansOf(activities);
            Assert.Equal(default, jobSpan.ParentSpanId);
            Assert.Equal(jobSpan.TraceId, createJobStateSpan.TraceId);
            Assert.Equal(jobSpan.SpanId, createJobStateSpan.ParentSpanId);
        }

        [Fact]
        public async Task WithAnUnrecordedCallerActivity_BothSpansAreInOneFreshTrace()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var callerActivity = new Activity("caller").Start();
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateSubmitterSendingJobState(submitterInstrumentation);

            await jobSubmitter.SubmitJob(new TaggedJobMessage("order-123"));

            var (createJobStateSpan, jobSpan) = SpansOf(activities);
            Assert.NotEqual(callerActivity.TraceId, jobSpan.TraceId);
            Assert.Equal(jobSpan.TraceId, createJobStateSpan.TraceId);
            Assert.Equal(jobSpan.SpanId, createJobStateSpan.ParentSpanId);
        }

        [Theory]
        [InlineData(CallerActivity.None, 0, 0)]
        [InlineData(CallerActivity.None, 1, 2)]
        [InlineData(CallerActivity.Unrecorded, 0, 20)]
        [InlineData(CallerActivity.Unrecorded, 1, 20)]
        [InlineData(CallerActivity.Recorded, 0, 20)]
        [InlineData(CallerActivity.Recorded, 1, 20)]
        public async Task CreateJobStateSpanFollowsTheSamplingDecisionOfTheJobSpanInItsTrace(CallerActivity callerActivity, int sampledRootsOutOfTen, int expectedRecordedJobSpans)
        {
            Activity.Current = null;
            var activities = new List<Activity>();
            using var activityListener = StartParentBasedListening(activities, sampledRootsOutOfTen);
            using var caller = StartCaller(callerActivity);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateSubmitterSendingJobState(submitterInstrumentation);

            for (var i = 0; i < 20; i++)
            {
                await jobSubmitter.SubmitJob(new TaggedJobMessage("order-123"));
            }

            var spanPairs = activities.Chunk(2).Select(pair => SpansOf([.. pair])).ToList();
            Assert.Equal(20, spanPairs.Count);
            Assert.All(spanPairs, spanPair =>
            {
                Assert.Equal(spanPair.JobSpan.TraceId, spanPair.CreateJobStateSpan.TraceId);
                Assert.Equal(spanPair.JobSpan.SpanId, spanPair.CreateJobStateSpan.ParentSpanId);
                Assert.Equal(spanPair.JobSpan.Recorded, spanPair.CreateJobStateSpan.Recorded);
            });
            Assert.Equal(expectedRecordedJobSpans, spanPairs.Count(spanPair => spanPair.JobSpan.Recorded));
        }

        [Fact]
        public async Task WhenTheTagCodeThrows_SendsNothingMarksTheProducerSpanAsFailedAndRethrowsTheSameException()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var jobSubmitter = CreateInstrumentedSubmitter<ThrowingTagsJobMessage>(submitterInstrumentation, fakeMessageBusClient, fakeMessageSender);
            var message = new ThrowingTagsJobMessage(new InvalidOperationException("boom"));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(message));

            Assert.Same(message.Exception, exception);
            Assert.Empty(fakeMessageSender.SentMessages);
            Assert.Empty(fakeMessageBusClient.CreatedSenders);
            AssertFailed(Assert.Single(activities));
        }

        [Fact]
        public async Task WhenCreateJobStateMessageCannotBeSent_MarksTheProducerSpanAsFailed()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(),
                new CallbackMessageSender(() => throw new InvalidOperationException("boom")));

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            AssertFailed(Assert.Single(activities));
        }

        [Fact]
        public async Task WhenTheBusSenderCannotBeCreated_MarksTheProducerSpanAsFailed()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient { FailureToThrowOnCreateMessageBusSender = new InvalidOperationException("boom") });

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            AssertFailed(Assert.Single(activities));
        }

        [Fact]
        public async Task InsideACallerActivity_ProducerSpanIsItsChildAndCurrentActivityIsRestored()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var callerActivity = StartCallerActivity();
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(submitterInstrumentation, new FakeMessageBusClient());

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal(callerActivity.SpanId, Assert.Single(activities).ParentSpanId);
            Assert.Same(callerActivity, Activity.Current);
        }

        [Fact]
        public async Task WhenSenderThrows_MarksTheProducerSpanAsFailed()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(new CallbackSender(() => throw new InvalidOperationException("boom"))));

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            AssertFailed(Assert.Single(activities));
        }

        [Fact]
        public async Task WithSendStepThatSkipsNext_StartsNoSpan()
        {
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            using var serviceProvider = new ServiceCollection().AddScoped<SkippingStep>().BuildServiceProvider();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(),
                sendStepRunner: CreateRunner(serviceProvider, typeof(SkippingStep)));

            await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Empty(activities);
        }

        [Fact]
        public async Task SendStepRunsOutsideTheProducerSpan()
        {
            var observedActivities = new List<Activity?>();
            var activities = new List<Activity>();
            using var activityListener = StartListening(activities);
            using var callerActivity = StartCallerActivity();
            using var submitterInstrumentation = new SubmitterInstrumentation();
            using var serviceProvider = new ServiceCollection().AddSingleton(observedActivities).AddScoped<CurrentActivityObservingStep>().BuildServiceProvider();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(),
                sendStepRunner: CreateRunner(serviceProvider, typeof(CurrentActivityObservingStep)));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal([callerActivity, callerActivity], observedActivities);
            Assert.Single(activities);
        }

        [Fact]
        public async Task WithoutListener_SendsTheJobWithoutASpanAndKeepsTheCallerActivityCurrent()
        {
            Activity? currentWhileSending = null;
            using var callerActivity = StartCallerActivity();
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<TaggedJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(new CallbackSender(() => currentWhileSending = Activity.Current)));

            var jobId = await jobSubmitter.SubmitJob(new TaggedJobMessage("order-123"));

            Assert.NotEqual(Guid.Empty, jobId.InnerId);
            Assert.Same(callerActivity, currentWhileSending);
            Assert.Null(callerActivity.GetTagItem("order.id"));
        }

        [Theory]
        [InlineData(SpanAvailability.Started, "success")]
        [InlineData(SpanAvailability.Started, "failed")]
        [InlineData(SpanAvailability.NoListener, "success")]
        [InlineData(SpanAvailability.NoListener, "failed")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "success")]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan, "failed")]
        public async Task Outcome_IsSetOnlyOnTheSpanStartedForTheJobMessage(SpanAvailability spanAvailability, string outcome)
        {
            using var spanScenario = new SpanScenario(spanAvailability);
            using var submitterInstrumentation = new SubmitterInstrumentation();
            var jobSubmitter = CreateInstrumentedSubmitter<SomeJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(outcome == "failed" ? new CallbackSender(() => throw new InvalidOperationException("boom")) : null));

            await Record.ExceptionAsync(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            spanScenario.AssertOutcome("flowly.send some-job-queue", outcome);
        }

        private static JobSubmitter<TaggedJobMessage> CreateSubmitterSendingJobState(SubmitterInstrumentation submitterInstrumentation)
            => CreateInstrumentedSubmitter<TaggedJobMessage>(
                submitterInstrumentation,
                new FakeMessageBusClient(),
                new SubmitterBackedMessageSender(new MessageSubmitter<FlowlysysCreateJobStateMessage>(
                    new FakeMessageBusClientRegistry(new FakeMessageBusClient()),
                    "create-job-state-queue",
                    "primary",
                    submitterInstrumentation,
                    SendStepRunner.None)));

        private static (Activity CreateJobStateSpan, Activity JobSpan) SpansOf(List<Activity> activities)
        {
            Assert.Equal(["flowly.send create-job-state-queue", "flowly.send some-job-queue"], activities.Select(activity => activity.DisplayName));

            return (activities[0], activities[1]);
        }

        private static void AssertFailed(Activity activity)
        {
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal("failed", activity.GetTagItem("outcome"));
        }

        private static ActivityListener StartListening(List<Activity> stoppedActivities)
        {
            var activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == FlowlyInstrumentationConstants.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = stoppedActivities.Add,
            };

            ActivitySource.AddActivityListener(activityListener);

            return activityListener;
        }

        private static Activity StartCallerActivity() => new Activity("caller") { ActivityTraceFlags = ActivityTraceFlags.Recorded }.Start();

        private static Activity? StartCaller(CallerActivity callerActivity) => callerActivity switch
        {
            CallerActivity.Unrecorded => new Activity("caller").Start(),
            CallerActivity.Recorded => StartCallerActivity(),
            _ => null,
        };

        private static ActivityListener StartParentBasedListening(List<Activity> stoppedActivities, int sampledRootsOutOfTen)
        {
            var rootCount = 0;
            var activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == FlowlyInstrumentationConstants.ActivitySourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.Parent.TraceId == default
                    ? SampledWhen(rootCount++ % 10 < sampledRootsOutOfTen)
                    : SampledWhen(options.Parent.TraceFlags.HasFlag(ActivityTraceFlags.Recorded)),
                ActivityStopped = stoppedActivities.Add,
            };

            ActivitySource.AddActivityListener(activityListener);

            return activityListener;
        }

        private static ActivitySamplingResult SampledWhen(bool sampled) => sampled ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.PropagationData;
    }

    public class WithSendSteps
    {
        [Fact]
        public async Task StepRunsBeforeCreateJobStateMessageAndJobMessageAreSent()
        {
            var observations = new List<string>();
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            var services = new ServiceCollection();
            services.AddSingleton(observations);
            services.AddSingleton<Func<string>>(() => $"state:{fakeMessageSender.SentMessages.Count},job:{CountJobMessages(fakeMessageBusClient)}");
            services.AddScoped<ObservingStep>();
            using var serviceProvider = services.BuildServiceProvider();
            var jobSubmitter = CreateSubmitter(serviceProvider, fakeMessageSender, fakeMessageBusClient, typeof(ObservingStep));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Equal(["before:state:0,job:0", "after:state:1,job:1"], observations);
        }

        [Fact]
        public async Task StepThatThrows_SendsNeitherCreateJobStateMessageNorJobMessage()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            using var serviceProvider = CreateServiceProvider(typeof(RejectingStep));
            var jobSubmitter = CreateSubmitter(serviceProvider, fakeMessageSender, fakeMessageBusClient, typeof(RejectingStep));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Empty(fakeMessageSender.SentMessages);
            Assert.Empty(fakeMessageBusClient.CreatedSenders);
        }

        [Fact]
        public async Task StepThatThrows_ExceptionReachesCallerUnchanged()
        {
            using var serviceProvider = CreateServiceProvider(typeof(RejectingStep));
            var jobSubmitter = CreateSubmitter(serviceProvider, new FakeMessageSender(), new FakeMessageBusClient(), typeof(RejectingStep));

            var exception = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Equal("rejected", exception.Message);
        }

        [Fact]
        public async Task WithInvalidJobSubmitOptions_ThrowsArgumentExceptionBeforeTheStepsRun()
        {
            using var serviceProvider = CreateServiceProvider(typeof(RejectingStep));
            var jobSubmitter = CreateSubmitter(serviceProvider, new FakeMessageSender(), new FakeMessageBusClient(), typeof(RejectingStep));

            await Assert.ThrowsAsync<ArgumentException>(() => jobSubmitter.SubmitJob(new SomeJobMessage(), new JobSubmitOptions { CorrelationId = " " }));
        }

        [Fact]
        public async Task StepThatSkipsNext_ThrowsInvalidOperationExceptionAndSendsNothing()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            using var serviceProvider = CreateServiceProvider(typeof(SkippingStep));
            var jobSubmitter = CreateSubmitter(serviceProvider, fakeMessageSender, fakeMessageBusClient, typeof(SkippingStep));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => jobSubmitter.SubmitJob(new SomeJobMessage()));

            Assert.Contains("send step", exception.Message);
            Assert.Contains(nameof(SomeJobMessage), exception.Message);
            Assert.Empty(fakeMessageSender.SentMessages);
            Assert.Empty(fakeMessageBusClient.CreatedSenders);
        }

        [Fact]
        public async Task StepPassingThrough_ReturnsJobIdCarriedByBothMessages()
        {
            var fakeMessageSender = new FakeMessageSender();
            var fakeMessageBusClient = new FakeMessageBusClient();
            using var serviceProvider = CreateServiceProvider(typeof(PassThroughStep));
            var jobSubmitter = CreateSubmitter(serviceProvider, fakeMessageSender, fakeMessageBusClient, typeof(PassThroughStep));

            var jobId = await jobSubmitter.SubmitJob(new SomeJobMessage());

            var createJobState = Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            var (_, properties) = Assert.Single(fakeMessageBusClient.GetSender("some-job-queue").SentMessages);
            Assert.NotEqual(Guid.Empty, jobId.InnerId);
            Assert.Equal(jobId, createJobState.JobId);
            Assert.Equal(jobId.InnerId.ToString(), properties.MessageId);
        }

        [Fact]
        public async Task CreateJobStateMessage_DoesNotRunSteps()
        {
            var contexts = new List<SendStepContext<object>>();
            var services = new ServiceCollection();
            services.AddSingleton(contexts);
            services.AddScoped<ContextCapturingStep>();
            using var serviceProvider = services.BuildServiceProvider();
            var sendStepRunner = CreateRunner(serviceProvider, typeof(ContextCapturingStep));
            var runnerBackedMessageSender = new RunnerBackedMessageSender(sendStepRunner);
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(
                new FakeMessageBusClientRegistry(new FakeMessageBusClient()),
                "some-job-queue",
                "primary",
                runnerBackedMessageSender,
                new NullSubmitterInstrumentation(),
                sendStepRunner);

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.IsType<FlowlysysCreateJobStateMessage>(Assert.Single(runnerBackedMessageSender.SentMessages));
            Assert.IsType<SomeJobMessage>(Assert.Single(contexts).Message);
        }

        [Fact]
        public async Task PassesMessageAndCancellationTokenToTheStep()
        {
            var contexts = new List<SendStepContext<object>>();
            var services = new ServiceCollection();
            services.AddSingleton(contexts);
            services.AddScoped<ContextCapturingStep>();
            using var serviceProvider = services.BuildServiceProvider();
            var jobSubmitter = CreateSubmitter(serviceProvider, new FakeMessageSender(), new FakeMessageBusClient(), typeof(ContextCapturingStep));
            var message = new SomeJobMessage();
            using var cancellationTokenSource = new CancellationTokenSource();

            await jobSubmitter.SubmitJob(message, cancellationTokenSource.Token);

            var sendStepContext = Assert.Single(contexts);
            Assert.Same(message, sendStepContext.Message);
            Assert.Equal(cancellationTokenSource.Token, sendStepContext.CancellationToken);
        }

        [Fact]
        public async Task StepForAnotherMessageType_DoesNotRun()
        {
            var fakeMessageSender = new FakeMessageSender();
            using var serviceProvider = CreateServiceProvider(typeof(OtherMessageStep));
            var jobSubmitter = CreateSubmitter(serviceProvider, fakeMessageSender, new FakeMessageBusClient(), typeof(OtherMessageStep));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Single(fakeMessageSender.SentMessages);
        }

        [Fact]
        public async Task WithoutRegisteredSteps_CreatesNoScope()
        {
            var fakeMessageSender = new FakeMessageSender();
            var jobSubmitter = new JobSubmitter<SomeJobMessage>(
                new FakeMessageBusClientRegistry(new FakeMessageBusClient()),
                "some-job-queue",
                "primary",
                fakeMessageSender,
                new NullSubmitterInstrumentation(),
                new SendStepRunner([], new ThrowingServiceScopeFactory()));

            await jobSubmitter.SubmitJob(new SomeJobMessage());

            Assert.Single(fakeMessageSender.SentMessages);
        }

        private static ServiceProvider CreateServiceProvider(params Type[] stepTypes)
        {
            var services = new ServiceCollection();

            foreach (var stepType in stepTypes)
            {
                services.AddScoped(stepType);
            }

            return services.BuildServiceProvider();
        }

        private static JobSubmitter<SomeJobMessage> CreateSubmitter(
            IServiceProvider serviceProvider,
            IMessageSender messageSender,
            FakeMessageBusClient messageBusClient,
            params Type[] stepTypes)
            => new(new FakeMessageBusClientRegistry(messageBusClient), "some-job-queue", "primary", messageSender, new NullSubmitterInstrumentation(), CreateRunner(serviceProvider, stepTypes));

        private static int CountJobMessages(FakeMessageBusClient messageBusClient)
            => messageBusClient.CreatedSenders.Contains("some-job-queue") ? messageBusClient.GetSender("some-job-queue").SentMessages.Count : 0;
    }

    public enum CallerActivity
    {
        None,
        Unrecorded,
        Recorded,
    }

    private static SendStepRunner CreateRunner(IServiceProvider serviceProvider, params Type[] stepTypes)
        => new(
            stepTypes.Select(stepType => new SendStepRegistration(stepType, SendStepRegistration.ResolveFilterType(stepType))),
            serviceProvider.GetRequiredService<IServiceScopeFactory>());

    private static JobSubmitter<TMessage> CreateInstrumentedSubmitter<TMessage>(
        ISubmitterInstrumentation submitterInstrumentation,
        FakeMessageBusClient messageBusClient,
        IMessageSender? messageSender = null,
        ISendStepRunner? sendStepRunner = null) where TMessage : IJobMessage
        => new(
            new FakeMessageBusClientRegistry(messageBusClient),
            "some-job-queue",
            "primary",
            messageSender ?? new FakeMessageSender(),
            submitterInstrumentation,
            sendStepRunner ?? SendStepRunner.None);

    private sealed class FixedIdentityProvider(string? submittedBy) : IJobSubmitterIdentityProvider
    {
        public int Calls { get; private set; }

        public string? GetSubmittedBy()
        {
            Calls++;
            return submittedBy;
        }
    }

    private sealed class NeverCompletingMessageSender : IMessageSender
    {
        public Task Send<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
            => new TaskCompletionSource().Task;
    }

    private sealed class CallbackSender(Action onSend) : IMessageBusSender
    {
        public async Task SendMessage<TMessage>(TMessage message, MessageProperties messageProperties, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            onSend();
        }

        public Task SendEmptyMessage(MessageProperties messageProperties, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SendRawMessage(string rawBody, IReadOnlyDictionary<string, object> applicationProperties, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private sealed class CallbackMessageSender(Action onSend) : IMessageSender
    {
        public async Task Send<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
        {
            await Task.Yield();
            onSend();
        }
    }

    private sealed class SubmitterBackedMessageSender(IMessageSubmitter<FlowlysysCreateJobStateMessage> createJobStateSubmitter) : IMessageSender
    {
        public Task Send<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
            => createJobStateSubmitter.Submit(Assert.IsType<FlowlysysCreateJobStateMessage>(message), cancellationToken);
    }

    private sealed class CurrentActivityObservingStep(List<Activity?> observedActivities) : SendStep
    {
        public override async Task Handle(SendStepContext<object> context, SendStepDelegate next)
        {
            observedActivities.Add(Activity.Current);
            await next();
            observedActivities.Add(Activity.Current);
        }
    }

    private sealed class RunnerBackedMessageSender(ISendStepRunner sendStepRunner) : IMessageSender
    {
        public List<object> SentMessages { get; } = [];

        public Task Send<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
            => sendStepRunner.Run(message!, cancellationToken, () =>
            {
                SentMessages.Add(message!);

                return Task.CompletedTask;
            });
    }

    private sealed class ThrowingServiceScopeFactory : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("no scope expected");
    }

    private sealed class ObservingStep(List<string> observations, Func<string> probe) : SendStep
    {
        public override async Task Handle(SendStepContext<object> context, SendStepDelegate next)
        {
            observations.Add($"before:{probe()}");
            await next();
            observations.Add($"after:{probe()}");
        }
    }

    private sealed class RejectingStep : SendStep
    {
        public override Task Handle(SendStepContext<object> context, SendStepDelegate next)
            => throw new UnauthorizedAccessException("rejected");
    }

    private sealed class SkippingStep : SendStep
    {
        public override Task Handle(SendStepContext<object> context, SendStepDelegate next) => Task.CompletedTask;
    }

    private sealed class PassThroughStep : SendStep;

    private sealed class OtherMessageStep : SendStep<OtherMessage>
    {
        public override Task Handle(SendStepContext<OtherMessage> context, SendStepDelegate next) => throw new UnauthorizedAccessException("rejected");
    }

    private sealed class ContextCapturingStep(List<SendStepContext<object>> contexts) : SendStep
    {
        public override Task Handle(SendStepContext<object> context, SendStepDelegate next)
        {
            contexts.Add(context);

            return next();
        }
    }

    private record OtherMessage;

    private record TaggedJobMessage(string OrderId) : IJobMessage, IOpenTelemetryTagsProvider
    {
        public string Description => "some description";
        public string JobTypeName => "TaggedJob";

        public IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags() => [new("order.id", OrderId)];
    }

    private record ThrowingTagsJobMessage(Exception Exception) : IJobMessage, IOpenTelemetryTagsProvider
    {
        public string Description => "some description";
        public string JobTypeName => "ThrowingTagsJob";

        public IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags() => throw Exception;
    }

    [JobStartTimeout("02:00:00")]
    private record ShortStartTimeoutJobMessage : IJobMessage
    {
        public string Description => "some description";
        public string JobTypeName => "ShortStartTimeoutJob";
    }

    private record SomeJobMessage : IJobMessage
    {
        public string Description => "some description";
        public string JobTypeName => "SomeJob";
    }
}

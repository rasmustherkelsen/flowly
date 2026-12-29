using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using Flowly.Transport;

namespace Flowly.AzureServiceBus.Tests;

public class MessageBusSenderTests
{
    public class SendMessage
    {
        [Fact]
        public async Task WhenNoLimitConfigured_DoesNotThrow()
        {
            var sender = new MessageBusSender(new FakeServiceBusSender(), null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);
        }

        [Fact]
        public async Task WhenMessageIsWithinLimit_DoesNotThrow()
        {
            var sender = new MessageBusSender(new FakeServiceBusSender(), 1024);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);
        }

        [Fact]
        public async Task WhenMessageExceedsLimit_ThrowsMessageTooLargeException()
        {
            var sender = new MessageBusSender(new FakeServiceBusSender(), 1);

            var exception = await Assert.ThrowsAsync<MessageTooLargeException>(() => sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty));

            Assert.Equal(FakeServiceBusSender.QueueName, exception.QueueName);
            Assert.Equal(1, exception.MaxSizeBytes);
            Assert.True(exception.ActualSizeBytes > 1);
        }

        [Fact]
        public async Task WithoutExtraApplicationProperties_DoesNotSetAnyExtraProperties()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.False(serviceBusSender.LastSentMessage!.ApplicationProperties.ContainsKey(FlowlyMessageProperties.TargetSubscription));
        }

        [Fact]
        public async Task WithCustomProperties_SetsThemAsApplicationProperties()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);
            var messageProperties = new MessageProperties("m", "c") { CustomProperties = new Dictionary<string, string> { ["tenant"] = "contoso" } };

            await sender.SendMessage(new TestMessage("hello"), messageProperties);

            Assert.Equal("contoso", serviceBusSender.LastSentMessage!.ApplicationProperties["tenant"]);
        }

        [Fact]
        public async Task WithExtraApplicationProperties_SetsThemOnTheOutgoingMessage()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null, new Dictionary<string, object> { [FlowlyMessageProperties.TargetSubscription] = "my-subscription" });

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.Equal("my-subscription", serviceBusSender.LastSentMessage!.ApplicationProperties[FlowlyMessageProperties.TargetSubscription]);
        }

        [Fact]
        public async Task WithStartBefore_SetsItAsUnixMillisecondsApplicationProperty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c") { StartBefore = startBefore });

            Assert.Equal(startBefore.ToUnixTimeMilliseconds(), serviceBusSender.LastSentMessage!.ApplicationProperties[FlowlyMessageProperties.StartBefore]);
        }

        [Fact]
        public async Task WithoutStartBefore_DoesNotSetTheApplicationProperty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.False(serviceBusSender.LastSentMessage!.ApplicationProperties.ContainsKey(FlowlyMessageProperties.StartBefore));
        }

        [Fact]
        public async Task WithSubmittedBy_SetsItAsStringApplicationProperty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c") { SubmittedBy = "user-1" });

            Assert.Equal("user-1", serviceBusSender.LastSentMessage!.ApplicationProperties[FlowlyMessageProperties.SubmittedBy]);
        }

        [Fact]
        public async Task WithoutSubmittedBy_DoesNotSetTheApplicationProperty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.False(serviceBusSender.LastSentMessage!.ApplicationProperties.ContainsKey(FlowlyMessageProperties.SubmittedBy));
        }

        [Fact]
        public async Task WithRequeuedDeadLetterId_SetsItAsApplicationProperty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c") { RequeuedDeadLetterId = "dl-123" });

            Assert.Equal("dl-123", serviceBusSender.LastSentMessage!.ApplicationProperties[FlowlyMessageProperties.RequeuedDeadLetterId]);
        }

        [Fact]
        public async Task WithoutRequeuedDeadLetterId_DoesNotSetTheApplicationProperty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.False(serviceBusSender.LastSentMessage!.ApplicationProperties.ContainsKey(FlowlyMessageProperties.RequeuedDeadLetterId));
        }

        [Fact]
        public async Task WhenMessageIdIsProvided_SendsItUnchanged()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("original-id", "correlation"));

            Assert.Equal("original-id", serviceBusSender.LastSentMessage!.MessageId);
        }
    }

    public class SendRawMessage
    {
        [Fact]
        public async Task WhenNoLimitConfigured_DoesNotThrow()
        {
            var sender = new MessageBusSender(new FakeServiceBusSender(), null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());
        }

        [Fact]
        public async Task WhenMessageIsWithinLimit_DoesNotThrow()
        {
            var sender = new MessageBusSender(new FakeServiceBusSender(), 1024);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());
        }

        [Fact]
        public async Task WhenMessageExceedsLimit_ThrowsMessageTooLargeException()
        {
            var sender = new MessageBusSender(new FakeServiceBusSender(), 1);

            var exception = await Assert.ThrowsAsync<MessageTooLargeException>(() => sender.SendRawMessage("hello", new Dictionary<string, object>()));

            Assert.Equal(FakeServiceBusSender.QueueName, exception.QueueName);
            Assert.Equal(1, exception.MaxSizeBytes);
            Assert.True(exception.ActualSizeBytes > 1);
        }

        [Fact]
        public async Task SetsNonEmptyMessageId()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());

            Assert.False(string.IsNullOrEmpty(serviceBusSender.LastSentMessage!.MessageId));
            Assert.True(Guid.TryParse(serviceBusSender.LastSentMessage.MessageId, out _));
        }

        [Fact]
        public async Task SendingTheSameMessageTwice_UsesDifferentMessageIds()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());
            var firstMessageId = serviceBusSender.LastSentMessage!.MessageId;
            await sender.SendRawMessage("hello", new Dictionary<string, object>());
            var secondMessageId = serviceBusSender.LastSentMessage!.MessageId;

            Assert.NotEqual(firstMessageId, secondMessageId);
        }

        [Fact]
        public async Task PreservesBodyAndApplicationProperties()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);
            var applicationProperties = new Dictionary<string, object>
            {
                [FlowlyMessageProperties.TargetSubscription] = "warehouse",
                ["custom-property"] = "value"
            };

            await sender.SendRawMessage("hello", applicationProperties);

            var sentMessage = serviceBusSender.LastSentMessage!;
            Assert.Equal("hello", sentMessage.Body.ToString());
            Assert.Equal("warehouse", sentMessage.ApplicationProperties[FlowlyMessageProperties.TargetSubscription]);
            Assert.Equal("value", sentMessage.ApplicationProperties["custom-property"]);
            Assert.False(sentMessage.ApplicationProperties.ContainsKey(FlowlyMessageProperties.RetryCount));
        }

        [Fact]
        public async Task StripsBrokerDeadLetterPropertiesCaseInsensitively()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var messageBusSender = new MessageBusSender(serviceBusSender, null);
            var applicationProperties = new Dictionary<string, object>
            {
                ["custom-property"] = "value",
                ["DeadLetterReason"] = "max-delivery-count-exceeded",
                ["DeadLetterErrorDescription"] = "handler threw",
                ["deadletterreason"] = "lowercase-reason",
                ["DEADLETTERERRORDESCRIPTION"] = "uppercase-description"
            };

            await messageBusSender.SendRawMessage("hello", applicationProperties);

            var sentMessage = serviceBusSender.LastSentMessage!;
            Assert.Equal("value", sentMessage.ApplicationProperties["custom-property"]);
            Assert.False(sentMessage.ApplicationProperties.ContainsKey("DeadLetterReason"));
            Assert.False(sentMessage.ApplicationProperties.ContainsKey("DeadLetterErrorDescription"));
            Assert.False(sentMessage.ApplicationProperties.ContainsKey("deadletterreason"));
            Assert.False(sentMessage.ApplicationProperties.ContainsKey("DEADLETTERERRORDESCRIPTION"));
        }

        [Fact]
        public async Task WithExtraApplicationProperties_SetsThemOnTheOutgoingMessage()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var messageBusSender = new MessageBusSender(
                serviceBusSender,
                null,
                new Dictionary<string, object> { [FlowlyMessageProperties.TargetSubscription] = "my-subscription" });
            var applicationProperties = new Dictionary<string, object>
            {
                ["custom-property"] = "value"
            };

            await messageBusSender.SendRawMessage("hello", applicationProperties);

            var sentMessage = serviceBusSender.LastSentMessage!;
            Assert.Equal("value", sentMessage.ApplicationProperties["custom-property"]);
            Assert.Equal("my-subscription", sentMessage.ApplicationProperties[FlowlyMessageProperties.TargetSubscription]);
        }

        [Fact]
        public async Task WhenActivityCurrentIsActive_OverwritesTraceparentAndSetsTracestateWhenNonEmpty()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var messageBusSender = new MessageBusSender(serviceBusSender, null);
            var applicationProperties = new Dictionary<string, object>
            {
                ["traceparent"] = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01",
                ["tracestate"] = "vendor=stale"
            };

            using var activity = new Activity("requeue");
            activity.SetIdFormat(ActivityIdFormat.W3C);
            activity.TraceStateString = "vendor=requeue";
            activity.Start();

            await messageBusSender.SendRawMessage("hello", applicationProperties);

            var sentMessage = serviceBusSender.LastSentMessage!;
            Assert.Equal(activity.Id, sentMessage.ApplicationProperties["traceparent"]);
            Assert.Equal("vendor=requeue", sentMessage.ApplicationProperties["tracestate"]);
        }

        [Fact]
        public async Task WhenActivityCurrentHasEmptyTraceState_OverwritesTraceparentWithoutSettingTracestate()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var messageBusSender = new MessageBusSender(serviceBusSender, null);
            var applicationProperties = new Dictionary<string, object>
            {
                ["traceparent"] = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01"
            };

            using var activity = new Activity("requeue");
            activity.SetIdFormat(ActivityIdFormat.W3C);
            activity.Start();

            await messageBusSender.SendRawMessage("hello", applicationProperties);

            var sentMessage = serviceBusSender.LastSentMessage!;
            Assert.Equal(activity.Id, sentMessage.ApplicationProperties["traceparent"]);
            Assert.False(sentMessage.ApplicationProperties.ContainsKey("tracestate"));
        }

        [Fact]
        public async Task WhenActivityCurrentHasEmptyTraceState_RemovesStaleTracestate()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var messageBusSender = new MessageBusSender(serviceBusSender, null);
            var applicationProperties = new Dictionary<string, object>
            {
                ["traceparent"] = "00-0123456789abcdef0123456789abcdef-0123456789abcdef-01",
                ["tracestate"] = "vendor=stale"
            };

            using var activity = new Activity("requeue");
            activity.SetIdFormat(ActivityIdFormat.W3C);
            activity.Start();

            await messageBusSender.SendRawMessage("hello", applicationProperties);

            var sentMessage = serviceBusSender.LastSentMessage!;
            Assert.Equal(activity.Id, sentMessage.ApplicationProperties["traceparent"]);
            Assert.False(sentMessage.ApplicationProperties.ContainsKey("tracestate"));
        }
    }

    public class DisposeAsync
    {
        [Fact]
        public async Task DisposesTheWrappedServiceBusSender()
        {
            var serviceBusSender = new FakeServiceBusSender();
            var sender = new MessageBusSender(serviceBusSender, null);

            await sender.DisposeAsync();

            Assert.True(serviceBusSender.DisposeAsyncCalled);
        }
    }

    private record TestMessage(string Value);

    private class FakeServiceBusSender : ServiceBusSender
    {
        public const string QueueName = "test-queue";

        public ServiceBusMessage? LastSentMessage { get; private set; }

        public bool DisposeAsyncCalled { get; private set; }

        public override string EntityPath => QueueName;

        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            LastSentMessage = message;
            return Task.CompletedTask;
        }

        public override ValueTask DisposeAsync()
        {
            DisposeAsyncCalled = true;
            return ValueTask.CompletedTask;
        }
    }
}
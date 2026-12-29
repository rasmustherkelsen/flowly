using System.Threading.Channels;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;

namespace Flowly.InMemory.Tests;

public class InMemoryMessageBusSenderTests
{
    private static (InMemoryBroker broker, InMemoryMessageBusSender sender) CreateQueueSender(
        long? maxMessageSizeBytes = null)
    {
        var options = new InMemoryOptions { MaxMessageSizeBytes = maxMessageSizeBytes ?? 1_048_576 };
        var broker = new InMemoryBroker(options);
        var sender = new InMemoryMessageBusSender("test-queue", broker, options, SenderMode.Queue);
        return (broker, sender);
    }

    public class SendMessage
    {
        [Fact]
        public async Task WritesSerializedMessageToQueue()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.True(broker.GetQueue("test-queue").Reader.TryRead(out var envelope));
            Assert.Contains("hello", envelope.RawBody);
        }

        [Fact]
        public async Task SetsMessageIdOnEnvelope()
        {
            var (broker, sender) = CreateQueueSender();
            var props = MessageProperties.Empty with { MessageId = "my-id" };

            await sender.SendMessage(new TestMessage("x"), props);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal("my-id", envelope!.MessageId);
        }

        [Fact]
        public async Task GeneratesMessageIdWhenNotProvided()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.NotEmpty(envelope!.MessageId);
        }

        [Fact]
        public async Task SetsRetryCountInApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();
            var props = MessageProperties.Empty with { RetryCount = 2 };

            await sender.SendMessage(new TestMessage("x"), props);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal(2, envelope!.ApplicationProperties[FlowlyMessageProperties.RetryCount]);
        }

        [Fact]
        public async Task SetsStartBeforeInApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty with { StartBefore = startBefore });

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal(startBefore.ToUnixTimeMilliseconds(), envelope!.ApplicationProperties[FlowlyMessageProperties.StartBefore]);
        }

        [Fact]
        public async Task SetsSubmittedByInApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty with { SubmittedBy = "user-1" });

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal("user-1", envelope!.ApplicationProperties[FlowlyMessageProperties.SubmittedBy]);
        }

        [Fact]
        public async Task WithoutSubmittedBy_LeavesItOutOfApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.False(envelope!.ApplicationProperties.ContainsKey(FlowlyMessageProperties.SubmittedBy));
        }

        [Fact]
        public async Task WithSessionId_WritesToSessionChannel()
        {
            var options = new InMemoryOptions();
            var broker = new InMemoryBroker(options);
            var sender = new InMemoryMessageBusSender("test-queue", broker, options, SenderMode.Queue);
            var props = MessageProperties.Empty with { SessionId = "lane-1" };

            await sender.SendMessage(new TestMessage("x"), props);

            Assert.True(broker.GetSessionChannel("test-queue", "lane-1").Reader.TryRead(out _));
            Assert.False(broker.GetQueue("test-queue").Reader.TryRead(out _));
        }

        [Fact]
        public async Task WithScheduledEnqueueTime_DoesNotWriteDirectlyToQueue()
        {
            var (broker, sender) = CreateQueueSender();
            var props = MessageProperties.Empty with { ScheduledEnqueueTime = DateTimeOffset.UtcNow.AddHours(1) };

            await sender.SendMessage(new TestMessage("x"), props);

            Assert.False(broker.GetQueue("test-queue").Reader.TryRead(out _));
        }

        [Fact]
        public async Task WithScheduledEnqueueTime_DeliversAfterDelay()
        {
            var (broker, sender) = CreateQueueSender();
            var props = MessageProperties.Empty with { ScheduledEnqueueTime = DateTimeOffset.UtcNow.AddSeconds(-1) };

            await sender.SendMessage(new TestMessage("x"), props);
            broker.DeliverReadyScheduledMessages();

            Assert.True(broker.GetQueue("test-queue").Reader.TryRead(out _));
        }

        [Fact]
        public async Task WhenMessageExceedsLimit_ThrowsMessageTooLargeException()
        {
            var (_, sender) = CreateQueueSender(maxMessageSizeBytes: 1);

            var exception = await Assert.ThrowsAsync<MessageTooLargeException>(
                () => sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty));

            Assert.Equal("test-queue", exception.QueueName);
            Assert.Equal(1, exception.MaxSizeBytes);
            Assert.True(exception.ActualSizeBytes > 1);
        }
    }

    public class ReferencePassing
    {
        [Fact]
        public async Task StoresOriginalMessageReferenceInEnvelope()
        {
            var options = new InMemoryOptions { EnableReferencePassing = true };
            var broker = new InMemoryBroker(options);
            var sender = new InMemoryMessageBusSender("test-queue", broker, options, SenderMode.Queue);
            var message = new TestMessage("ref");

            await sender.SendMessage(message, MessageProperties.Empty);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Same(message, envelope!.OriginalMessage);
        }

        [Fact]
        public async Task RawBodyIsEmptyWhenReferencePassingEnabled()
        {
            var options = new InMemoryOptions { EnableReferencePassing = true };
            var broker = new InMemoryBroker(options);
            var sender = new InMemoryMessageBusSender("test-queue", broker, options, SenderMode.Queue);

            await sender.SendMessage(new TestMessage("ref"), MessageProperties.Empty);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal(string.Empty, envelope!.RawBody);
        }

        [Fact]
        public async Task MessageSizeIsNotValidatedWhenReferencePassingEnabled()
        {
            var options = new InMemoryOptions { EnableReferencePassing = true, MaxMessageSizeBytes = 1 };
            var broker = new InMemoryBroker(options);
            var sender = new InMemoryMessageBusSender("test-queue", broker, options, SenderMode.Queue);

            await sender.SendMessage(new TestMessage("this-would-exceed-1-byte"), MessageProperties.Empty);

            Assert.True(broker.GetQueue("test-queue").Reader.TryRead(out _));
        }

        [Fact]
        public async Task WithRequeuedDeadLetterId_StoresHeaderInApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty with { RequeuedDeadLetterId = "dl-789" });

            Assert.True(broker.GetQueue("test-queue").Reader.TryRead(out var envelope));
            Assert.Equal("dl-789", envelope.ApplicationProperties[FlowlyMessageProperties.RequeuedDeadLetterId]);
        }
    }

    public class SendEmptyMessage
    {
        [Fact]
        public async Task WritesEnvelopeWithEmptyBody()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendEmptyMessage(MessageProperties.Empty);

            Assert.True(broker.GetQueue("test-queue").Reader.TryRead(out var envelope));
            Assert.Equal(string.Empty, envelope.RawBody);
        }
    }

    public class SendRawMessage
    {
        [Fact]
        public async Task WritesRawBodyToQueue()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendRawMessage("{\"x\":1}", new Dictionary<string, object>());

            Assert.True(broker.GetQueue("test-queue").Reader.TryRead(out var envelope));
            Assert.Equal("{\"x\":1}", envelope.RawBody);
        }

        [Fact]
        public async Task CopiesApplicationPropertiesOntoEnvelope()
        {
            var (broker, sender) = CreateQueueSender();
            var props = new Dictionary<string, object> { ["key"] = "value" };

            await sender.SendRawMessage("{}", props);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal("value", envelope!.ApplicationProperties["key"]);
        }

        [Fact]
        public async Task SetsNonEmptyMessageId()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendRawMessage("{}", new Dictionary<string, object>());

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.True(Guid.TryParse(envelope!.MessageId, out _));
        }

        [Fact]
        public async Task SendingTheSameMessageTwice_UsesDifferentMessageIds()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendRawMessage("{}", new Dictionary<string, object>());
            await sender.SendRawMessage("{}", new Dictionary<string, object>());

            broker.GetQueue("test-queue").Reader.TryRead(out var firstEnvelope);
            broker.GetQueue("test-queue").Reader.TryRead(out var secondEnvelope);
            Assert.NotEqual(firstEnvelope!.MessageId, secondEnvelope!.MessageId);
        }

        [Fact]
        public async Task WhenMessageExceedsLimit_ThrowsMessageTooLargeException()
        {
            var (_, sender) = CreateQueueSender(maxMessageSizeBytes: 1);

            await Assert.ThrowsAsync<MessageTooLargeException>(
                () => sender.SendRawMessage("hello", new Dictionary<string, object>()));
        }
    }

    public class TopicFanOut
    {
        [Fact]
        public async Task PublishesToAllSubscriptions()
        {
            var options = new InMemoryOptions();
            var broker = new InMemoryBroker(options);
            broker.GetEventSubscriptionChannel("events", "handler-a");
            broker.GetEventSubscriptionChannel("events", "handler-b");

            var sender = new InMemoryMessageBusSender("events", broker, options, SenderMode.Topic);

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty);

            Assert.True(broker.GetEventSubscriptionChannel("events", "handler-a").Reader.TryRead(out _));
            Assert.True(broker.GetEventSubscriptionChannel("events", "handler-b").Reader.TryRead(out _));
        }

        [Fact]
        public async Task WithTargetSubscription_PublishesOnlyToMatchingSubscription()
        {
            var options = new InMemoryOptions();
            var broker = new InMemoryBroker(options);
            broker.GetEventSubscriptionChannel("events", "handler-a");
            broker.GetEventSubscriptionChannel("events", "handler-b");

            var sender = new InMemoryMessageBusSender("events", broker, options, SenderMode.TopicRetry);
            var props = new Dictionary<string, object> { [FlowlyMessageProperties.TargetSubscription] = "handler-a" };

            await sender.SendRawMessage("{}", props);

            Assert.True(broker.GetEventSubscriptionChannel("events", "handler-a").Reader.TryRead(out _));
            Assert.False(broker.GetEventSubscriptionChannel("events", "handler-b").Reader.TryRead(out _));
        }
    }

    public class StreamRouting
    {
        [Fact]
        public async Task SendMessage_AppendsToStreamLogInsteadOfClassicQueue()
        {
            var options = new InMemoryOptions();
            var manifest = new StreamQueueManifest();
            manifest.MarkAsStream("orders-stream", null, null);
            var broker = new InMemoryBroker(options, manifest);
            var sender = new InMemoryMessageBusSender("orders-stream", broker, options, SenderMode.Queue);

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty);

            Assert.Equal(1, broker.GetOrCreateStreamLog("orders-stream").TailOffset);
            Assert.False(broker.GetQueue("orders-stream").Reader.TryRead(out _));
        }

        [Fact]
        public async Task SendRawMessage_AppendsToStreamLogInsteadOfClassicQueue()
        {
            var options = new InMemoryOptions();
            var manifest = new StreamQueueManifest();
            manifest.MarkAsStream("orders-stream", null, null);
            var broker = new InMemoryBroker(options, manifest);
            var sender = new InMemoryMessageBusSender("orders-stream", broker, options, SenderMode.Queue);

            await sender.SendRawMessage("{}", new Dictionary<string, object>());

            Assert.Equal(1, broker.GetOrCreateStreamLog("orders-stream").TailOffset);
            Assert.False(broker.GetQueue("orders-stream").Reader.TryRead(out _));
        }
    }

    public class ReplyTo
    {
        [Fact]
        public async Task WithReplyTo_StoresReplyToInApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();
            var props = MessageProperties.Empty with { ReplyTo = "reply-queue" };

            await sender.SendMessage(new TestMessage("x"), props);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal("reply-queue", envelope!.ApplicationProperties["flowly-reply-to"]);
        }

        [Fact]
        public async Task WithoutReplyTo_DoesNotAddReplyToKey()
        {
            var (broker, sender) = CreateQueueSender();

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.False(envelope!.ApplicationProperties.ContainsKey("flowly-reply-to"));
        }
    }

    public class CustomProperties
    {
        [Fact]
        public async Task StoresThemInApplicationProperties()
        {
            var (broker, sender) = CreateQueueSender();
            var props = MessageProperties.Empty with { CustomProperties = new Dictionary<string, string> { ["tenant"] = "contoso" } };

            await sender.SendMessage(new TestMessage("x"), props);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            Assert.Equal("contoso", envelope!.ApplicationProperties["tenant"]);
        }

        [Fact]
        public async Task KeyNamedLikeFormerInternalKeys_DoesNotCollideWithCorrelationId()
        {
            var (broker, sender) = CreateQueueSender();
            var props = new MessageProperties("m", "real-correlation") { CustomProperties = new Dictionary<string, string> { ["correlationId"] = "custom" } };

            await sender.SendMessage(new TestMessage("x"), props);

            broker.GetQueue("test-queue").Reader.TryRead(out var envelope);
            var received = InMemoryReceivedMessage<TestMessage>.BuildProperties(envelope!, null);
            Assert.Equal("real-correlation", received.CorrelationId);
            Assert.Equal("custom", received.CustomProperties["correlationId"]);
        }
    }

    private record TestMessage(string Value);
}

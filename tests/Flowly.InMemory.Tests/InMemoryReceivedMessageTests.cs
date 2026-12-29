using System.Threading.Channels;
using Flowly.Transport;

namespace Flowly.InMemory.Tests;

public class InMemoryReceivedMessageTests
{
    public class Body
    {
        [Fact]
        public void WithOriginalMessage_ReturnsReferenceWithoutDeserialization()
        {
            var original = new TestPayload("hello");
            var envelope = BuildEnvelope(originalMessage: original);
            var deadLetterChannel = Channel.CreateUnbounded<InMemoryEnvelope>();
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, deadLetterChannel);

            Assert.Same(original, receivedMessage.Body);
        }

        [Fact]
        public void WithoutOriginalMessage_DeserializesFromRawBody()
        {
            var envelope = BuildEnvelope(rawBody: """{"Value":"world"}""");
            var deadLetterChannel = Channel.CreateUnbounded<InMemoryEnvelope>();
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, deadLetterChannel);

            Assert.Equal("world", receivedMessage.Body.Value);
        }

        [Fact]
        public void WithOriginalMessageOfWrongType_FallsBackToDeserialization()
        {
            var envelope = BuildEnvelope(rawBody: """{"Value":"fallback"}""", originalMessage: new OtherPayload());
            var deadLetterChannel = Channel.CreateUnbounded<InMemoryEnvelope>();
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, deadLetterChannel);

            Assert.Equal("fallback", receivedMessage.Body.Value);
        }
    }

    public class Properties
    {
        [Fact]
        public void WithApplicationAndFlowlyProperties_ExposesOnlyApplicationOnesAsCustomProperties()
        {
            var envelope = BuildEnvelope(applicationProperties: new Dictionary<string, object>
            {
                ["tenant"] = "contoso",
                ["flowly-reply-to"] = "reply-queue",
                [FlowlyMessageProperties.RetryCount] = 2,
                ["traceparent"] = "00-trace-01"
            });
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, Channel.CreateUnbounded<InMemoryEnvelope>());

            Assert.Equal(["tenant"], receivedMessage.Properties.CustomProperties.Keys);
        }

        [Fact]
        public void WithStartBeforeProperty_ExtractsStartBefore()
        {
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var envelope = BuildEnvelope(applicationProperties: new Dictionary<string, object> { [FlowlyMessageProperties.StartBefore] = startBefore.ToUnixTimeMilliseconds() });
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, Channel.CreateUnbounded<InMemoryEnvelope>());

            Assert.Equal(startBefore, receivedMessage.Properties.StartBefore);
            Assert.Empty(receivedMessage.Properties.CustomProperties);
        }

        [Fact]
        public void WithSubmittedByProperty_ExtractsSubmittedByAndLeavesItOutOfCustomProperties()
        {
            var envelope = BuildEnvelope(applicationProperties: new Dictionary<string, object> { [FlowlyMessageProperties.SubmittedBy] = "user-1" });
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, Channel.CreateUnbounded<InMemoryEnvelope>());

            Assert.Equal("user-1", receivedMessage.Properties.SubmittedBy);
            Assert.Empty(receivedMessage.Properties.CustomProperties);
        }

        [Fact]
        public void WithoutSubmittedByProperty_SubmittedByIsNull()
        {
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(BuildEnvelope(), Channel.CreateUnbounded<InMemoryEnvelope>());

            Assert.Null(receivedMessage.Properties.SubmittedBy);
        }

        [Fact]
        public void WithoutApplicationProperties_CustomPropertiesAreEmpty()
        {
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(BuildEnvelope(), Channel.CreateUnbounded<InMemoryEnvelope>());

            Assert.Empty(receivedMessage.Properties.CustomProperties);
        }

        [Fact]
        public void WithReplyTo_ExtractsReplyToFromApplicationProperties()
        {
            var envelope = BuildEnvelope(applicationProperties: new Dictionary<string, object> { ["flowly-reply-to"] = "reply-queue" });
            var deadLetterChannel = Channel.CreateUnbounded<InMemoryEnvelope>();
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, deadLetterChannel);

            Assert.Equal("reply-queue", receivedMessage.Properties.ReplyTo);
        }

        [Fact]
        public void WithoutReplyTo_ReplyToIsNull()
        {
            var envelope = BuildEnvelope();
            var deadLetterChannel = Channel.CreateUnbounded<InMemoryEnvelope>();
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, deadLetterChannel);

            Assert.Null(receivedMessage.Properties.ReplyTo);
        }

        [Fact]
        public void WithRequeuedDeadLetterId_PopulatesPropertyAndLeavesItOutOfCustomProperties()
        {
            var envelope = BuildEnvelope(applicationProperties: new Dictionary<string, object> { [FlowlyMessageProperties.RequeuedDeadLetterId] = "dl-789" });
            var deadLetterChannel = Channel.CreateUnbounded<InMemoryEnvelope>();
            var receivedMessage = new InMemoryReceivedMessage<TestPayload>(envelope, deadLetterChannel);

            Assert.Equal("dl-789", receivedMessage.Properties.RequeuedDeadLetterId);
            Assert.Empty(receivedMessage.Properties.CustomProperties);
        }
    }

    private static InMemoryEnvelope BuildEnvelope(
        string rawBody = "",
        object? originalMessage = null,
        Dictionary<string, object>? applicationProperties = null)
        => new(
            Guid.NewGuid().ToString(),
            rawBody,
            applicationProperties ?? new Dictionary<string, object>(),
            DateTimeOffset.UtcNow,
            OriginalMessage: originalMessage);

    private record TestPayload(string Value);
    private record OtherPayload;
}

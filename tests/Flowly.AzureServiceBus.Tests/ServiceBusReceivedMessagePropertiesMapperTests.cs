using System.Text;
using Flowly.Transport;
using Azure.Messaging.ServiceBus;

namespace Flowly.AzureServiceBus.Tests;

public class ServiceBusReceivedMessagePropertiesMapperTests
{
    public class Map
    {
        [Fact]
        public void PopulatesMessageIdAndCorrelationId()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(messageId: "m-abc", correlationId: "c-xyz");

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal("m-abc", messageProperties.MessageId);
            Assert.Equal("c-xyz", messageProperties.CorrelationId);
        }

        [Fact]
        public void WithoutMessageIdOrCorrelationId_DefaultsBothToEmptyString()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage();

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.NotNull(messageProperties.MessageId);
            Assert.NotNull(messageProperties.CorrelationId);
            Assert.Equal(string.Empty, messageProperties.MessageId);
            Assert.Equal(string.Empty, messageProperties.CorrelationId);
        }

        [Fact]
        public void PopulatesSessionId()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(sessionId: "session-1");

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal("session-1", messageProperties.SessionId);
        }

        [Fact]
        public void PopulatesDeliveryCount()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(deliveryCount: 4);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(4, messageProperties.DeliveryCount);
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(2, true)]
        public void SetsRedeliveredWhenDeliveryCountIsAboveOne(int deliveryCount, bool expected)
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(deliveryCount: deliveryCount);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(expected, messageProperties.Redelivered);
        }

        [Fact]
        public void PopulatesStartBeforeFromApplicationProperty()
        {
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.StartBefore] = startBefore.ToUnixTimeMilliseconds() });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(startBefore, messageProperties.StartBefore);
            Assert.Empty(messageProperties.CustomProperties);
        }

        [Fact]
        public void WithIntStartBeforeApplicationProperty_PopulatesStartBefore()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.StartBefore] = 1_700_000_000 });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000), messageProperties.StartBefore);
        }

        [Fact]
        public void WithStringStartBeforeApplicationProperty_PopulatesStartBeforeAndLeavesItOutOfCustomProperties()
        {
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.StartBefore] = startBefore.ToUnixTimeMilliseconds().ToString() });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(startBefore, messageProperties.StartBefore);
            Assert.Empty(messageProperties.CustomProperties);
        }

        [Fact]
        public void WithUtf8BytesStartBeforeApplicationProperty_PopulatesStartBefore()
        {
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var bytes = Encoding.UTF8.GetBytes(startBefore.ToUnixTimeMilliseconds().ToString());
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.StartBefore] = bytes });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(startBefore, messageProperties.StartBefore);
        }

        [Fact]
        public void WithUnparseableStartBeforeApplicationProperty_StartBeforeIsNull()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.StartBefore] = "not-a-timestamp" });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Null(messageProperties.StartBefore);
        }

        [Fact]
        public void WithoutStartBeforeProperty_StartBeforeIsNull()
        {
            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(ServiceBusModelFactory.ServiceBusReceivedMessage());

            Assert.Null(messageProperties.StartBefore);
        }

        [Fact]
        public void PopulatesSubmittedByFromApplicationPropertyAndLeavesItOutOfCustomProperties()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.SubmittedBy] = "user-1" });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal("user-1", messageProperties.SubmittedBy);
            Assert.Empty(messageProperties.CustomProperties);
        }

        [Fact]
        public void WithoutSubmittedByProperty_SubmittedByIsNull()
        {
            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(ServiceBusModelFactory.ServiceBusReceivedMessage());

            Assert.Null(messageProperties.SubmittedBy);
        }

        [Fact]
        public void PopulatesRequeuedDeadLetterIdFromApplicationPropertyAndLeavesItOutOfCustomProperties()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                properties: new Dictionary<string, object> { [FlowlyMessageProperties.RequeuedDeadLetterId] = "dl-123" });

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal("dl-123", messageProperties.RequeuedDeadLetterId);
            Assert.Empty(messageProperties.CustomProperties);
        }

        [Fact]
        public void WithoutRequeuedDeadLetterIdProperty_RequeuedDeadLetterIdIsNull()
        {
            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(ServiceBusModelFactory.ServiceBusReceivedMessage());

            Assert.Null(messageProperties.RequeuedDeadLetterId);
        }

        [Fact]
        public void PopulatesTraceparentAndTracestateFromApplicationProperties()
        {
            var applicationProperties = new Dictionary<string, object>
            {
                ["traceparent"] = "00-trace-01",
                ["tracestate"] = "vendor=value"
            };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal("00-trace-01", messageProperties.Traceparent);
            Assert.Equal("vendor=value", messageProperties.Tracestate);
        }

        [Fact]
        public void WithoutTraceHeaders_LeavesTraceparentAndTracestateNull()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage();

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Null(messageProperties.Traceparent);
            Assert.Null(messageProperties.Tracestate);
        }

        [Fact]
        public void WithoutApplicationProperties_LeavesCustomPropertiesEmpty()
        {
            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(ServiceBusModelFactory.ServiceBusReceivedMessage());

            Assert.Empty(messageProperties.CustomProperties);
        }

        [Fact]
        public void PopulatesCustomPropertiesFromStringApplicationProperties()
        {
            var applicationProperties = new Dictionary<string, object>
            {
                ["tenant"] = "contoso",
                [FlowlyMessageProperties.RetryCount] = 2,
                [FlowlyMessageProperties.TargetSubscription] = "sub",
                ["traceparent"] = "00-trace-01",
                ["attempts"] = 4
            };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(["tenant"], messageProperties.CustomProperties.Keys);
            Assert.Equal("contoso", messageProperties.CustomProperties["tenant"]);
        }

        [Fact]
        public void WithReplyTo_PopulatesReplyTo()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(replyTo: "reply-queue");

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal("reply-queue", messageProperties.ReplyTo);
        }

        [Fact]
        public void WithEmptyReplyTo_LeavesReplyToNull()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(replyTo: string.Empty);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Null(messageProperties.ReplyTo);
        }

        [Fact]
        public void WithoutRetryCountApplicationProperty_DefaultsRetryCountToZero()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage();

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(0, messageProperties.RetryCount);
        }

        [Fact]
        public void WithIntRetryCountApplicationProperty_PopulatesRetryCount()
        {
            var applicationProperties = new Dictionary<string, object> { ["flowly-retry-count"] = 2 };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(2, messageProperties.RetryCount);
        }

        [Fact]
        public void WithLongRetryCountApplicationProperty_PopulatesRetryCount()
        {
            var applicationProperties = new Dictionary<string, object> { ["flowly-retry-count"] = 3L };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(3, messageProperties.RetryCount);
        }

        [Fact]
        public void WithFourByteLittleEndianRetryCountApplicationProperty_PopulatesRetryCount()
        {
            var applicationProperties = new Dictionary<string, object> { ["flowly-retry-count"] = new byte[] { 5, 0, 0, 0 } };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(5, messageProperties.RetryCount);
        }

        [Fact]
        public void WithMalformedByteArrayRetryCountApplicationProperty_DefaultsRetryCountToZero()
        {
            var applicationProperties = new Dictionary<string, object> { ["flowly-retry-count"] = new byte[] { 1, 2 } };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(0, messageProperties.RetryCount);
        }

        [Fact]
        public void WithUnsupportedRetryCountApplicationPropertyType_DefaultsRetryCountToZeroWithoutThrowing()
        {
            var applicationProperties = new Dictionary<string, object> { ["flowly-retry-count"] = "not-a-number" };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(properties: applicationProperties);

            var messageProperties = ServiceBusReceivedMessagePropertiesMapper.Map(serviceBusReceivedMessage);

            Assert.Equal(0, messageProperties.RetryCount);
        }
    }
}

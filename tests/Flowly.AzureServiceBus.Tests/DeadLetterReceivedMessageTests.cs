using Azure.Messaging.ServiceBus;

namespace Flowly.AzureServiceBus.Tests;

public class DeadLetterReceivedMessageTests
{
    public class Constructor
    {
        [Fact]
        public void PopulatesAllFieldsFromReceivedMessage()
        {
            var enqueuedTime = DateTimeOffset.Parse("2026-04-19T12:00:00Z");
            var applicationProperties = new Dictionary<string, object>
            {
                ["custom"] = "value",
                ["DeadLetterReason"] = "max-delivery-count-exceeded",
                ["DeadLetterErrorDescription"] = "handler kept throwing"
            };

            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("raw-body-contents"),
                messageId: "msg-123",
                properties: applicationProperties,
                enqueuedTime: enqueuedTime);
            var deadLetterReceivedMessage = new DeadLetterReceivedMessage(serviceBusReceivedMessage);

            Assert.Equal("msg-123", deadLetterReceivedMessage.MessageId);
            Assert.Equal("raw-body-contents", deadLetterReceivedMessage.RawBody);
            Assert.Equal("value", deadLetterReceivedMessage.ApplicationProperties["custom"]);
            Assert.Equal("max-delivery-count-exceeded", deadLetterReceivedMessage.DeadLetterReason);
            Assert.Equal("handler kept throwing", deadLetterReceivedMessage.DeadLetterErrorDescription);
            Assert.Equal(enqueuedTime, deadLetterReceivedMessage.EnqueuedTime);
        }

        [Fact]
        public void ExcludesBrokerDeadLetterPropertiesFromApplicationPropertiesCaseInsensitively()
        {
            var applicationProperties = new Dictionary<string, object>
            {
                ["custom"] = "value",
                ["flowly-retry-count"] = 3,
                ["DeadLetterReason"] = "max-delivery-count-exceeded",
                ["DeadLetterErrorDescription"] = "handler kept throwing",
                ["deadletterreason"] = "lowercase-reason",
                ["DEADLETTERERRORDESCRIPTION"] = "uppercase-description"
            };
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("raw-body-contents"),
                messageId: "msg-123",
                properties: applicationProperties);

            var deadLetterReceivedMessage = new DeadLetterReceivedMessage(serviceBusReceivedMessage);

            Assert.Equal("max-delivery-count-exceeded", deadLetterReceivedMessage.DeadLetterReason);
            Assert.Equal("handler kept throwing", deadLetterReceivedMessage.DeadLetterErrorDescription);
            Assert.Equal(2, deadLetterReceivedMessage.ApplicationProperties.Count);
            Assert.Equal("value", deadLetterReceivedMessage.ApplicationProperties["custom"]);
            Assert.Equal(3, deadLetterReceivedMessage.ApplicationProperties["flowly-retry-count"]);
            Assert.False(deadLetterReceivedMessage.ApplicationProperties.ContainsKey("DeadLetterReason"));
            Assert.False(deadLetterReceivedMessage.ApplicationProperties.ContainsKey("DeadLetterErrorDescription"));
            Assert.False(deadLetterReceivedMessage.ApplicationProperties.ContainsKey("deadletterreason"));
            Assert.False(deadLetterReceivedMessage.ApplicationProperties.ContainsKey("DEADLETTERERRORDESCRIPTION"));
        }

        [Fact]
        public void WithNoDeadLetterReason_PropertiesAreNull()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("body"),
                messageId: "msg-1");
            var deadLetterReceivedMessage = new DeadLetterReceivedMessage(serviceBusReceivedMessage);

            Assert.Null(deadLetterReceivedMessage.DeadLetterReason);
            Assert.Null(deadLetterReceivedMessage.DeadLetterErrorDescription);
        }

        [Fact]
        public void WithEmptyOrWhitespaceMessageId_GeneratesDistinctGuidMessageIds()
        {
            var firstMessage = new DeadLetterReceivedMessage(ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("body-1"),
                messageId: string.Empty));
            var secondMessage = new DeadLetterReceivedMessage(ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("body-2"),
                messageId: "   "));

            Assert.True(Guid.TryParse(firstMessage.MessageId, out _));
            Assert.True(Guid.TryParse(secondMessage.MessageId, out _));
            Assert.NotEqual(firstMessage.MessageId, secondMessage.MessageId);
        }
    }

    public class RawBody
    {
        [Fact]
        public void IsComputedFromTheRetainedServiceBusReceivedMessageRatherThanCachedAtConstruction()
        {
            var serviceBusReceivedMessage = ServiceBusModelFactory.ServiceBusReceivedMessage(
                body: BinaryData.FromString("raw-body-contents"),
                messageId: "msg-1");
            var deadLetterReceivedMessage = new DeadLetterReceivedMessage(serviceBusReceivedMessage);

            Assert.Equal("raw-body-contents", deadLetterReceivedMessage.RawBody);
            Assert.Equal(serviceBusReceivedMessage.Body.ToString(), deadLetterReceivedMessage.RawBody);
        }
    }
}

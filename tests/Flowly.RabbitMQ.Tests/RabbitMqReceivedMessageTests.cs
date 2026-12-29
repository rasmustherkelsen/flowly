using System.Text;
using System.Text.Json;
using Flowly.RabbitMQ.Tests.Fakes;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqReceivedMessageTests
{
    private static BasicDeliverEventArgs BuildArgs(TestMessage body, BasicProperties props, ulong deliveryTag = 1)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body);

        return new BasicDeliverEventArgs(
            "consumer",
            deliveryTag,
            false,
            "",
            "queue",
            props,
            json);
    }

    public class Body
    {
        [Fact]
        public void WithValidJson_DeserializesBody()
        {
            var args = BuildArgs(new TestMessage("hello"), new BasicProperties());

            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), args);

            Assert.Equal("hello", message.Body.Value);
        }

        [Fact]
        public void BodyIsLazilyDeserialized()
        {
            var args = BuildArgs(new TestMessage("lazy"), new BasicProperties());
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), args);

            var first = message.Body;
            var second = message.Body;

            Assert.Same(first, second);
        }

        [Fact]
        public void WhenUnderlyingBufferIsMutatedAfterConstruction_StillDeserializesOriginalBytes()
        {
            var originalBytes = JsonSerializer.SerializeToUtf8Bytes(new TestMessage("original"));
            var args = new BasicDeliverEventArgs("consumer", 1, false, "", "queue", new BasicProperties(), originalBytes);
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), args);

            Array.Clear(originalBytes);

            Assert.Equal("original", message.Body.Value);
        }
    }

    public class Properties
    {
        [Fact]
        public void WithMessageIdAndCorrelationId_ExtractsBoth()
        {
            var props = new BasicProperties { MessageId = "msg-1", CorrelationId = "corr-1" };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal("msg-1", message.Properties.MessageId);
            Assert.Equal("corr-1", message.Properties.CorrelationId);
        }

        [Fact]
        public void WithStartBeforeHeader_ExtractsStartBefore()
        {
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.StartBefore] = startBefore.ToUnixTimeMilliseconds() }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal(startBefore, message.Properties.StartBefore);
            Assert.Empty(message.Properties.CustomProperties);
        }

        [Fact]
        public void WithNoHeaders_StartBeforeIsNull()
        {
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), new BasicProperties()));

            Assert.Null(message.Properties.StartBefore);
        }

        [Fact]
        public void WithSubmittedByHeaderAsBytes_ExtractsSubmittedByAndLeavesItOutOfCustomProperties()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.SubmittedBy] = Encoding.UTF8.GetBytes("jörgen") }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal("jörgen", message.Properties.SubmittedBy);
            Assert.Empty(message.Properties.CustomProperties);
        }

        [Fact]
        public void WithNoHeaders_SubmittedByIsNull()
        {
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), new BasicProperties()));

            Assert.Null(message.Properties.SubmittedBy);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ExposesTheRedeliveredFlag(bool redelivered)
        {
            var args = new BasicDeliverEventArgs("consumer", 1, redelivered, "", "queue", new BasicProperties(), JsonSerializer.SerializeToUtf8Bytes(new TestMessage("x")));
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), args);

            Assert.Equal(redelivered, message.Properties.Redelivered);
        }

        [Fact]
        public void WithNoHeaders_RetryCountIsZero()
        {
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), new BasicProperties()));

            Assert.Equal(0, message.Properties.RetryCount);
        }

        [Fact]
        public void WithRetryCountHeaderAsInt_ExtractsRetryCount()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.RetryCount] = 5 }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal(5, message.Properties.RetryCount);
        }

        [Fact]
        public void WithRetryCountHeaderAsBytes_ExtractsRetryCount()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.RetryCount] = Encoding.UTF8.GetBytes("3") }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal(3, message.Properties.RetryCount);
        }

        [Fact]
        public void WithTraceparentHeader_ExtractsTraceparent()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["traceparent"] = Encoding.UTF8.GetBytes("00-trace-span-01") }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal("00-trace-span-01", message.Properties.Traceparent);
        }

        [Fact]
        public void WithNoHeaders_CustomPropertiesAreEmpty()
        {
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), new BasicProperties()));

            Assert.Empty(message.Properties.CustomProperties);
        }

        [Fact]
        public void WithApplicationHeaders_ExtractsCustomPropertiesFromBytesAndStrings()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?>
                {
                    ["tenant"] = Encoding.UTF8.GetBytes("contoso"),
                    ["user"] = "alice"
                }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal("contoso", message.Properties.CustomProperties["tenant"]);
            Assert.Equal("alice", message.Properties.CustomProperties["user"]);
        }

        [Fact]
        public void WithFlowlyBrokerAndTraceHeaders_ExcludesThemFromCustomProperties()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?>
                {
                    [FlowlyMessageProperties.RetryCount] = 2,
                    [FlowlyMessageProperties.TargetSubscription] = Encoding.UTF8.GetBytes("sub"),
                    ["traceparent"] = Encoding.UTF8.GetBytes("00-trace-span-01"),
                    ["x-stream-offset"] = 5L,
                    ["x-first-death-reason"] = Encoding.UTF8.GetBytes("rejected"),
                    ["x-last-death-queue"] = Encoding.UTF8.GetBytes("q"),
                    ["tenant"] = Encoding.UTF8.GetBytes("contoso")
                }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal(["tenant"], message.Properties.CustomProperties.Keys);
        }

        [Fact]
        public void WithTracestateHeader_ExtractsTracestate()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["tracestate"] = Encoding.UTF8.GetBytes("k=v") }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal("k=v", message.Properties.Tracestate);
        }

        [Fact]
        public void WithRequeuedDeadLetterIdHeader_ExtractsRequeuedDeadLetterIdAndLeavesItOutOfCustomProperties()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.RequeuedDeadLetterId] = Encoding.UTF8.GetBytes("dl-456") }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal("dl-456", message.Properties.RequeuedDeadLetterId);
            Assert.Empty(message.Properties.CustomProperties);
        }

        [Fact]
        public void WithNoHeaders_StreamOffsetIsNull()
        {
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), new BasicProperties()));

            Assert.Null(message.Properties.StreamOffset);
        }

        [Fact]
        public void WithStreamOffsetHeaderAsLong_ExtractsStreamOffset()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["x-stream-offset"] = 42L }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal(42L, message.Properties.StreamOffset);
        }

        [Fact]
        public void WithStreamOffsetHeaderAsBytes_ExtractsStreamOffset()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["x-stream-offset"] = Encoding.UTF8.GetBytes("99") }
            };
            var message = new RabbitMqReceivedMessage<TestMessage>(new ChannelStub(), BuildArgs(new TestMessage("x"), props));

            Assert.Equal(99L, message.Properties.StreamOffset);
        }
    }

    public class UntypedProperties
    {
        [Fact]
        public void WithApplicationHeader_ExtractsCustomProperties()
        {
            var props = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["tenant"] = Encoding.UTF8.GetBytes("contoso") }
            };
            var message = new RabbitMqUntypedReceivedMessage(BuildArgs(new TestMessage("x"), props));

            Assert.Equal("contoso", message.Properties.CustomProperties["tenant"]);
        }
    }

    public class Complete
    {
        [Fact]
        public async Task WhenNotAutoAck_AcksChannel()
        {
            var channel = new TrackingChannelStub();
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties(), 42), false);

            await message.Complete();

            Assert.Equal(42UL, channel.AckedDeliveryTag);
        }

        [Fact]
        public async Task WhenAutoAck_DoesNotAckChannel()
        {
            var channel = new TrackingChannelStub();
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties()), true);

            await message.Complete();

            Assert.Null(channel.AckedDeliveryTag);
        }

        [Fact]
        public async Task StreamDeliveryOfAClosedChannel_DoesNotAckChannel()
        {
            var channel = new TrackingChannelStub();
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties(), 42), false, true);
            await channel.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED"));

            await message.Complete();

            Assert.Null(channel.AckedDeliveryTag);
        }

        [Fact]
        public async Task StreamDeliveryWhoseChannelClosesDuringTheAck_Completes()
        {
            var channel = new TrackingChannelStub { AckException = new AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED")) };
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties(), 42), false, true);

            await message.Complete();
        }

        [Fact]
        public async Task QueueDeliveryWhoseChannelIsClosed_Throws()
        {
            var channel = new TrackingChannelStub { AckException = new AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED")) };
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties(), 42), false);

            await Assert.ThrowsAsync<AlreadyClosedException>(() => message.Complete());
        }
    }

    public class DeadLetter
    {
        [Fact]
        public async Task WhenNotAutoAck_NacksChannel()
        {
            var channel = new TrackingChannelStub();
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties(), 7), false);

            await message.DeadLetter();

            Assert.Equal(7UL, channel.NackedDeliveryTag);
        }

        [Fact]
        public async Task WhenAutoAck_DoesNotNackChannel()
        {
            var channel = new TrackingChannelStub();
            var message = new RabbitMqReceivedMessage<TestMessage>(channel, BuildArgs(new TestMessage("x"), new BasicProperties()), true);

            await message.DeadLetter();

            Assert.Null(channel.NackedDeliveryTag);
        }
    }

    private record TestMessage(string Value);

    private class TrackingChannelStub : ChannelStub
    {
        public ulong? AckedDeliveryTag { get; private set; }
        public ulong? NackedDeliveryTag { get; private set; }

        public Exception? AckException { get; init; }

        public override ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default)
        {
            if (AckException is not null) return ValueTask.FromException(AckException);

            AckedDeliveryTag = deliveryTag;

            return ValueTask.CompletedTask;
        }

        public override ValueTask BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue, CancellationToken cancellationToken = default)
        {
            NackedDeliveryTag = deliveryTag;

            return ValueTask.CompletedTask;
        }
    }
}
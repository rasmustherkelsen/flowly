using System.Text;
using System.Text.Json;
using Flowly.RabbitMQ.Tests.Fakes;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqBatchReceivedMessageTests
{
    private static ReadOnlyMemory<byte> SerializeBody(TestMessage message)
    {
        return JsonSerializer.SerializeToUtf8Bytes(message);
    }

    public class Properties
    {
        [Fact]
        public void WithNoHeaders_RetryCountIsZero()
        {
            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                new BasicProperties());

            Assert.Equal(0, message.Properties.RetryCount);
        }

        [Fact]
        public void WithRetryCountHeader_ExtractsRetryCount()
        {
            var basicProperties = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.RetryCount] = 3 }
            };

            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                basicProperties);

            Assert.Equal(3, message.Properties.RetryCount);
        }

        [Fact]
        public void WithApplicationHeader_ExtractsCustomProperties()
        {
            var basicProperties = new BasicProperties
            {
                Headers = new Dictionary<string, object?>
                {
                    ["tenant"] = Encoding.UTF8.GetBytes("contoso"),
                    [FlowlyMessageProperties.RetryCount] = 1
                }
            };

            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                basicProperties);

            Assert.Equal(["tenant"], message.Properties.CustomProperties.Keys);
            Assert.Equal("contoso", message.Properties.CustomProperties["tenant"]);
        }

        [Fact]
        public void WithRetryCountHeaderAsBytes_ExtractsRetryCount()
        {
            var basicProperties = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { [FlowlyMessageProperties.RetryCount] = Encoding.UTF8.GetBytes("2") }
            };

            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                basicProperties);

            Assert.Equal(2, message.Properties.RetryCount);
        }

        [Fact]
        public void WithTraceparentHeader_ExtractsTraceparent()
        {
            var basicProperties = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["traceparent"] = Encoding.UTF8.GetBytes("00-abc-def-01") }
            };

            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                basicProperties);

            Assert.Equal("00-abc-def-01", message.Properties.Traceparent);
        }

        [Fact]
        public void WithTracestateHeader_ExtractsTracestate()
        {
            var basicProperties = new BasicProperties
            {
                Headers = new Dictionary<string, object?> { ["tracestate"] = Encoding.UTF8.GetBytes("vendor=value") }
            };

            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                basicProperties);

            Assert.Equal("vendor=value", message.Properties.Tracestate);
        }

        [Fact]
        public void WithNoTraceHeaders_TraceparentAndTracestateAreNull()
        {
            var message = new RabbitMqBatchReceivedMessage<TestMessage>(
                new FakeChannel(),
                1,
                SerializeBody(new TestMessage("x")),
                new BasicProperties());

            Assert.Null(message.Properties.Traceparent);
            Assert.Null(message.Properties.Tracestate);
        }
    }

    public class Complete
    {
        [Fact]
        public async Task WithOpenChannel_AcknowledgesTheDelivery()
        {
            var channel = new AcknowledgementRecordingChannel();
            var message = new RabbitMqBatchReceivedMessage<TestMessage>(channel, 4, SerializeBody(new TestMessage("x")), new BasicProperties());

            await message.Complete();

            Assert.Equal([4UL], channel.AcknowledgedDeliveryTags);
        }

        [Fact]
        public async Task WithChannelClosedByBroker_DoesNotAcknowledge()
        {
            var channel = new AcknowledgementRecordingChannel();
            await channel.RaiseChannelShutdown(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED"));
            var message = new RabbitMqBatchReceivedMessage<TestMessage>(channel, 4, SerializeBody(new TestMessage("x")), new BasicProperties());

            await message.Complete();

            Assert.Empty(channel.AcknowledgedDeliveryTags);
        }

        [Fact]
        public async Task WhenTheChannelClosesDuringTheAcknowledgement_DoesNotThrow()
        {
            var channel = new AcknowledgementRecordingChannel { ThrowAlreadyClosed = true };
            var message = new RabbitMqBatchReceivedMessage<TestMessage>(channel, 4, SerializeBody(new TestMessage("x")), new BasicProperties());

            await message.Complete();

            Assert.Empty(channel.AcknowledgedDeliveryTags);
        }
    }

    private record TestMessage(string Value);

    private sealed class AcknowledgementRecordingChannel : ChannelStub
    {
        private readonly List<ulong> _acknowledgedDeliveryTags = [];

        public bool ThrowAlreadyClosed { get; init; }
        public IReadOnlyList<ulong> AcknowledgedDeliveryTags => _acknowledgedDeliveryTags;

        public override ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default)
        {
            if (ThrowAlreadyClosed)
                throw new AlreadyClosedException(new ShutdownEventArgs(ShutdownInitiator.Peer, 406, "PRECONDITION_FAILED"));

            _acknowledgedDeliveryTags.Add(deliveryTag);
            return ValueTask.CompletedTask;
        }
    }

    private class FakeChannel : IChannel
    {
        public int ChannelNumber => 1;
        public ShutdownEventArgs? CloseReason => null;
        public TimeSpan ContinuationTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public string? CurrentQueue => null;
        public bool IsClosed => false;
        public bool IsOpen => true;
        public IAsyncBasicConsumer? DefaultConsumer { get; set; }

        public event AsyncEventHandler<BasicAckEventArgs>? BasicAcksAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<BasicNackEventArgs>? BasicNacksAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<BasicReturnEventArgs>? BasicReturnAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<ShutdownEventArgs>? ChannelShutdownAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<FlowControlEventArgs>? FlowControlAsync
        {
            add { }
            remove { }
        }

        public ValueTask BasicAckAsync(ulong deliveryTag, bool multiple, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask BasicNackAsync(ulong deliveryTag, bool multiple, bool requeue, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask BasicRejectAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        public Task BasicQosAsync(uint prefetchSize, ushort prefetchCount, bool global, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<string> BasicConsumeAsync(string queue, bool autoAck, string consumerTag, bool noLocal, bool exclusive, IDictionary<string, object?>? arguments, IAsyncBasicConsumer consumer, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task BasicCancelAsync(string consumerTag, bool noWait = false, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<BasicGetResult?> BasicGetAsync(string queue, bool autoAck, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default) where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            throw new NotImplementedException();
        }

        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default) where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            throw new NotImplementedException();
        }

        public ValueTask<ulong> GetNextPublishSequenceNumberAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> ConsumerCountAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> MessageCountAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeDeclareAsync(string exchange, string type, bool durable, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeDeclarePassiveAsync(string exchange, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeDeleteAsync(string exchange, bool ifUnused, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeBindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task ExchangeUnbindAsync(string destination, string source, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<QueueDeclareOk> QueueDeclareAsync(string queue, bool durable, bool exclusive, bool autoDelete, IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<QueueDeclareOk> QueueDeclarePassiveAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> QueueDeleteAsync(string queue, bool ifUnused, bool ifEmpty, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task QueueBindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, bool noWait = false, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task QueueUnbindAsync(string queue, string exchange, string routingKey, IDictionary<string, object?>? arguments = null, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<uint> QueuePurgeAsync(string queue, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TxSelectAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TxCommitAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task TxRollbackAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task CloseAsync(ushort replyCode, string replyText, bool abort, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task CloseAsync(ShutdownEventArgs reason, bool abort)
        {
            return Task.CompletedTask;
        }

        public Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
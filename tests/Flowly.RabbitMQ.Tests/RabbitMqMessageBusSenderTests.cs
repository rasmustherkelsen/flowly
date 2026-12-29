using System.Diagnostics;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqMessageBusSenderTests
{
    public class SendMessage
    {
        [Fact]
        public async Task WhenNoLimitConfigured_DoesNotThrow()
        {
            var sender = new RabbitMqMessageBusSender("test-queue", new SpyChannel(), null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);
        }

        [Fact]
        public async Task WhenMessageIsWithinLimit_DoesNotThrow()
        {
            var sender = new RabbitMqMessageBusSender("test-queue", new SpyChannel(), 1024);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);
        }

        [Fact]
        public async Task WhenMessageExceedsLimit_ThrowsMessageTooLargeException()
        {
            var sender = new RabbitMqMessageBusSender("test-queue", new SpyChannel(), 1);

            var exception = await Assert.ThrowsAsync<MessageTooLargeException>(() => sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty));

            Assert.Equal("test-queue", exception.QueueName);
            Assert.Equal(1, exception.MaxSizeBytes);
            Assert.True(exception.ActualSizeBytes > 1);
        }

        [Fact]
        public async Task WhenMessageIdIsProvided_PublishesItUnchanged()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("original-id", "correlation"));

            Assert.Equal("original-id", recordingChannel.LastBasicProperties!.MessageId);
        }

        [Fact]
        public async Task WithCustomProperties_PublishesThemAsHeaders()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);
            var messageProperties = new MessageProperties("m", "c") { CustomProperties = new Dictionary<string, string> { ["tenant"] = "contoso" } };

            await sender.SendMessage(new TestMessage("hello"), messageProperties);

            Assert.Equal("contoso", recordingChannel.LastBasicProperties!.Headers!["tenant"]);
        }

        [Fact]
        public async Task WithStartBefore_PublishesItAsUnixMillisecondsHeader()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);
            var startBefore = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c") { StartBefore = startBefore });

            Assert.Equal(startBefore.ToUnixTimeMilliseconds(), recordingChannel.LastBasicProperties!.Headers![FlowlyMessageProperties.StartBefore]);
        }

        [Fact]
        public async Task WithSubmittedBy_PublishesItAsHeader()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c") { SubmittedBy = "user-1" });

            Assert.Equal("user-1", recordingChannel.LastBasicProperties!.Headers![FlowlyMessageProperties.SubmittedBy]);
        }

        [Fact]
        public async Task WithoutSubmittedBy_DoesNotPublishTheHeader()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.False(recordingChannel.LastBasicProperties!.Headers!.ContainsKey(FlowlyMessageProperties.SubmittedBy));
        }

        [Fact]
        public async Task WhenMessageIdIsMissing_GeneratesOne()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendMessage(new TestMessage("hello"), MessageProperties.Empty);

            Assert.False(string.IsNullOrEmpty(recordingChannel.LastBasicProperties!.MessageId));
        }

        [Fact]
        public async Task WithSessionId_PublishesToExecutionLaneQueueOnDefaultExchange()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c", SessionId: "session-a"));

            Assert.Equal("", recordingChannel.LastExchange);
            Assert.Equal("test-queue.lane.session-a", recordingChannel.LastRoutingKey);
        }

        [Fact]
        public async Task WithRequeuedDeadLetterId_SetsHeader()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendMessage(new TestMessage("hello"), new MessageProperties("m", "c") { RequeuedDeadLetterId = "dl-456" });

            Assert.Equal("dl-456", recordingChannel.LastBasicProperties!.Headers![FlowlyMessageProperties.RequeuedDeadLetterId]);
        }
    }

    public class SendEmptyMessage
    {
        [Fact]
        public async Task WithSessionId_PublishesToExecutionLaneQueueOnDefaultExchange()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("recurring-jobs", recordingChannel, null);

            await sender.SendEmptyMessage(new MessageProperties("m", "", SessionId: "session-a"));

            Assert.Equal("", recordingChannel.LastExchange);
            Assert.Equal("recurring-jobs.lane.session-a", recordingChannel.LastRoutingKey);
        }
    }

    public class SendRawMessage
    {
        [Fact]
        public async Task WhenNoLimitConfigured_DoesNotThrow()
        {
            var sender = new RabbitMqMessageBusSender("test-queue", new SpyChannel(), null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());
        }

        [Fact]
        public async Task WhenMessageIsWithinLimit_DoesNotThrow()
        {
            var sender = new RabbitMqMessageBusSender("test-queue", new SpyChannel(), 1024);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());
        }

        [Fact]
        public async Task WhenMessageExceedsLimit_ThrowsMessageTooLargeException()
        {
            var sender = new RabbitMqMessageBusSender("test-queue", new SpyChannel(), 1);

            var exception = await Assert.ThrowsAsync<MessageTooLargeException>(() => sender.SendRawMessage("hello", new Dictionary<string, object>()));

            Assert.Equal("test-queue", exception.QueueName);
            Assert.Equal(1, exception.MaxSizeBytes);
            Assert.True(exception.ActualSizeBytes > 1);
        }

        [Fact]
        public async Task SetsNonEmptyMessageId()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());

            Assert.False(string.IsNullOrEmpty(recordingChannel.LastBasicProperties!.MessageId));
            Assert.True(Guid.TryParse(recordingChannel.LastBasicProperties.MessageId, out _));
        }

        [Fact]
        public async Task SendingTheSameMessageTwice_UsesDifferentMessageIds()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());
            var firstMessageId = recordingChannel.LastBasicProperties!.MessageId;
            await sender.SendRawMessage("hello", new Dictionary<string, object>());
            var secondMessageId = recordingChannel.LastBasicProperties!.MessageId;

            Assert.NotEqual(firstMessageId, secondMessageId);
        }

        [Fact]
        public async Task PreservesApplicationPropertiesAsHeaders()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);
            var applicationProperties = new Dictionary<string, object>
            {
                [FlowlyMessageProperties.TargetSubscription] = "warehouse",
                ["custom-header"] = "value"
            };

            await sender.SendRawMessage("hello", applicationProperties);

            var headers = recordingChannel.LastBasicProperties!.Headers!;
            Assert.Equal("warehouse", headers[FlowlyMessageProperties.TargetSubscription]);
            Assert.Equal("value", headers["custom-header"]);
            Assert.False(headers.ContainsKey(FlowlyMessageProperties.RetryCount));
        }

        [Fact]
        public async Task PublishesPersistentMessageToTheQueueOnTheDefaultExchange()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());

            Assert.Equal("", recordingChannel.LastExchange);
            Assert.Equal("test-queue", recordingChannel.LastRoutingKey);
            Assert.Equal(DeliveryModes.Persistent, recordingChannel.LastBasicProperties!.DeliveryMode);
        }

        [Fact]
        public async Task WhenActivityIsCurrent_AddsTraceparentHeader()
        {
            using var activityListener = new ActivityListener
            {
                ShouldListenTo = _ => true,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
            };
            ActivitySource.AddActivityListener(activityListener);
            using var activitySource = new ActivitySource(nameof(RabbitMqMessageBusSenderTests));
            using var activity = activitySource.StartActivity("test-activity");

            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());

            var headers = recordingChannel.LastBasicProperties!.Headers!;
            Assert.Equal(activity!.Id, headers["traceparent"]);
        }

        [Fact]
        public async Task WhenNoActivityIsCurrent_DoesNotAddTraceparentHeader()
        {
            var recordingChannel = new RecordingChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", recordingChannel, null);

            await sender.SendRawMessage("hello", new Dictionary<string, object>());

            var headers = recordingChannel.LastBasicProperties!.Headers!;
            Assert.False(headers.ContainsKey("traceparent"));
        }
    }

    public class PartitionedStreamRouting
    {
        [Fact]
        public async Task PublishesToExchangeNamedAfterTheQueueWithPartitionIndexAsRoutingKey()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 4);
            var channel = new CapturingChannel();
            var sender = new RabbitMqMessageBusSender("orders", channel, null, streamQueueManifest);

            await sender.SendMessage(new TestMessage("x"), new MessageProperties("id", "corr", PartitionKey: "customer-1"));

            var published = Assert.Single(channel.Published);
            Assert.Equal("orders", published.Exchange);
            Assert.True(int.TryParse(published.RoutingKey, out var partition));
            Assert.InRange(partition, 0, 3);
        }

        [Fact]
        public async Task SameKeyAlwaysRoutesToSameRoutingKey()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 4);
            var channel = new CapturingChannel();
            var sender = new RabbitMqMessageBusSender("orders", channel, null, streamQueueManifest);

            for (var i = 0; i < 5; i++)
                await sender.SendMessage(new TestMessage(i.ToString()), new MessageProperties("id", "corr", PartitionKey: "customer-1"));

            Assert.Single(channel.Published.Select(p => p.RoutingKey).Distinct());
        }

        [Fact]
        public async Task WithoutPartitionKey_DistributesAcrossPartitionsRoundRobin()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 4);
            var channel = new CapturingChannel();
            var sender = new RabbitMqMessageBusSender("orders", channel, null, streamQueueManifest);

            for (var i = 0; i < 8; i++)
                await sender.SendMessage(new TestMessage(i.ToString()), new MessageProperties("id", "corr"));

            var routingKeys = channel.Published.Select(p => p.RoutingKey).ToList();
            Assert.Equal(4, routingKeys.Distinct().Count());
            Assert.All(Enumerable.Range(0, 4), partition => Assert.Equal(2, routingKeys.Count(k => k == partition.ToString())));
        }

        [Fact]
        public async Task NonPartitionedQueue_PublishesToDefaultExchangeWithQueueNameAsRoutingKey()
        {
            var channel = new CapturingChannel();
            var sender = new RabbitMqMessageBusSender("orders", channel, null);

            await sender.SendMessage(new TestMessage("x"), MessageProperties.Empty);

            var published = Assert.Single(channel.Published);
            Assert.Equal("", published.Exchange);
            Assert.Equal("orders", published.RoutingKey);
        }
    }

    public class DisposeAsync
    {
        [Fact]
        public async Task ClosesAndDisposesTheChannel()
        {
            var channel = new SpyChannel();
            var sender = new RabbitMqMessageBusSender("test-queue", channel, null);

            await sender.DisposeAsync();

            Assert.True(channel.WasClosed);
            Assert.True(channel.WasDisposed);
        }
    }

    private record TestMessage(string Value);

    private class CapturingChannel : SpyChannel
    {
        public List<(string Exchange, string RoutingKey)> Published { get; } = [];

        public override ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
        {
            Published.Add((exchange, routingKey));
            return ValueTask.CompletedTask;
        }
    }

    private class RecordingChannel : SpyChannel
    {
        public IReadOnlyBasicProperties? LastBasicProperties { get; private set; }
        public string? LastExchange { get; private set; }
        public string? LastRoutingKey { get; private set; }

        public override ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
        {
            LastBasicProperties = basicProperties;
            LastExchange = exchange;
            LastRoutingKey = routingKey;
            return ValueTask.CompletedTask;
        }
    }

    private class SpyChannel : IChannel
    {
        public bool WasClosed { get; private set; }
        public bool WasDisposed { get; private set; }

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

        public virtual ValueTask BasicPublishAsync<TProperties>(string exchange, string routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            return ValueTask.CompletedTask;
        }

        public ValueTask BasicPublishAsync<TProperties>(CachedString exchange, CachedString routingKey, bool mandatory, TProperties basicProperties, ReadOnlyMemory<byte> body, CancellationToken cancellationToken = default)
            where TProperties : IReadOnlyBasicProperties, IAmqpHeader
        {
            return ValueTask.CompletedTask;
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
            WasClosed = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync(ShutdownEventArgs reason, bool abort)
        {
            WasClosed = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync(ShutdownEventArgs reason, bool abort, CancellationToken cancellationToken)
        {
            WasClosed = true;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
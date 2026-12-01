using Flowly.MessageInfrastructure.Registration;
using Flowly.RabbitMQ.Tests.Fakes;
using Flowly.Transport;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqMessagingTopologyCreatorTests
{
    public class CreateTopology
    {
        [Fact]
        public async Task PassesCancellationTokenToConnectionPool()
        {
            using var cts = new CancellationTokenSource();
            var pool = new SpyConnectionPool(new TopologyChannel());
            var creator = new RabbitMqMessagingTopologyCreator(pool);

            await creator.CreateTopology([new FakeQueueDescription("order-placed")], cts.Token);

            Assert.Equal(cts.Token, pool.ReceivedCancellationToken);
        }

        [Fact]
        public async Task PassesCancellationTokenToChannelCreation()
        {
            using var cts = new CancellationTokenSource();
            var pool = new SpyConnectionPool(new TopologyChannel());
            var creator = new RabbitMqMessagingTopologyCreator(pool);

            await creator.CreateTopology([new FakeQueueDescription("order-placed")], cts.Token);

            Assert.Equal(cts.Token, pool.Connection.ReceivedCancellationToken);
        }

        [Fact]
        public async Task PassesCancellationTokenToAllChannelOperations()
        {
            using var cts = new CancellationTokenSource();
            var channel = new TopologyChannel();
            var pool = new SpyConnectionPool(channel);
            var creator = new RabbitMqMessagingTopologyCreator(pool);

            await creator.CreateTopology([new FakeQueueDescription("order-placed")], cts.Token);

            Assert.NotEmpty(channel.ReceivedCancellationTokens);
            Assert.All(channel.ReceivedCancellationTokens, token => Assert.Equal(cts.Token, token));
        }
    }

    public class CreateTopologyForStreamQueues
    {
        private static (DeclareCapturingChannel Channel, RabbitMqMessagingTopologyCreator Creator) Build(StreamQueueManifest streamQueueManifest)
        {
            var channel = new DeclareCapturingChannel();
            return (channel, new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel), streamQueueManifest));
        }

        [Fact]
        public async Task DeclaresStreamQueueWithStreamQueueType()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("telemetry", null, null);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("telemetry")], CancellationToken.None);

            var declaration = Assert.Single(channel.DeclaredQueues);
            Assert.Equal("telemetry", declaration.Queue);
            Assert.Equal("stream", declaration.Arguments?["x-queue-type"]);
        }

        [Fact]
        public async Task WithoutRetention_SetsOnlyQueueType()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("telemetry", null, null);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("telemetry")], CancellationToken.None);

            var declaration = Assert.Single(channel.DeclaredQueues);
            Assert.Equal(["x-queue-type"], declaration.Arguments?.Keys);
        }

        [Fact]
        public async Task WithMaxAge_SetsMaxAgeInSecondsSuffixFormat()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("telemetry", 3600, null);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("telemetry")], CancellationToken.None);

            var declaration = Assert.Single(channel.DeclaredQueues);
            Assert.Equal("3600s", declaration.Arguments?["x-max-age"]);
            Assert.False(declaration.Arguments?.ContainsKey("x-max-length-bytes"));
        }

        [Fact]
        public async Task WithMaxLengthBytes_SetsMaxLengthBytes()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("telemetry", null, 5_000_000);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("telemetry")], CancellationToken.None);

            var declaration = Assert.Single(channel.DeclaredQueues);
            Assert.Equal(5_000_000L, declaration.Arguments?["x-max-length-bytes"]);
            Assert.False(declaration.Arguments?.ContainsKey("x-max-age"));
        }

        [Fact]
        public async Task DoesNotDeclareDeadLetterOrRetryInfrastructureForStreamQueue()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("telemetry", null, null);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("telemetry")], CancellationToken.None);

            Assert.Empty(channel.DeclaredExchanges);
            Assert.DoesNotContain(channel.DeclaredQueues, q => q.Queue.EndsWith(".dead-letter") || q.Queue.EndsWith(".retry"));
        }

        [Fact]
        public async Task UnmarkedQueue_StillGetsClassicTopology()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("telemetry", null, null);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("order-placed")], CancellationToken.None);

            Assert.Contains("order-placed.dlx", channel.DeclaredExchanges);
            Assert.Contains(channel.DeclaredQueues, q => q.Queue == "order-placed.dead-letter");
            Assert.Contains(channel.DeclaredQueues, q => q.Queue == "order-placed.retry");
            Assert.Contains(channel.DeclaredQueues, q => q.Queue == "order-placed");
        }

        [Fact]
        public async Task WithoutStreamQueueManifest_DeclaresClassicTopology()
        {
            var channel = new DeclareCapturingChannel();
            var creator = new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel));

            await creator.CreateTopology([new FakeQueueDescription("telemetry")], CancellationToken.None);

            Assert.Contains(channel.DeclaredQueues, q => q.Queue == "telemetry.retry");
        }
    }

    public class CreateTopologyForReplyQueues
    {
        private static DeclareCapturingChannel CreateChannel(List<DeclareCapturingChannel> channels)
        {
            var channel = new DeclareCapturingChannel();
            channels.Add(channel);

            return channel;
        }

        [Fact]
        public async Task WhenReplyQueueIsMissing_DeclaresQueueWithoutArguments()
        {
            var channel = new DeclareCapturingChannel();
            var creator = new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel));

            await creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller")], CancellationToken.None);

            var declaration = Assert.Single(channel.DeclaredQueues);
            Assert.Equal("ask-reply-caller", declaration.Queue);
            Assert.True(declaration.Arguments is null || declaration.Arguments.Count == 0);
        }

        [Fact]
        public async Task WhenReplyQueueIsMissing_DeclaresNoDeadLetterOrRetryInfrastructure()
        {
            var channel = new DeclareCapturingChannel();
            var creator = new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel));

            await creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller")], CancellationToken.None);

            Assert.Empty(channel.DeclaredExchanges);
            Assert.Empty(channel.Bindings);
            Assert.DoesNotContain(channel.DeclaredQueues, q => q.Queue.EndsWith(".dead-letter") || q.Queue.EndsWith(".retry"));
        }

        [Fact]
        public async Task WhenReplyQueueExists_LeavesItUnchanged()
        {
            var channel = new DeclareCapturingChannel();
            channel.ExistingQueues.Add("ask-reply-caller");
            var creator = new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel));

            await creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller")], CancellationToken.None);

            Assert.Equal(["ask-reply-caller"], channel.PassiveDeclarations);
            Assert.Empty(channel.DeclaredQueues);
            Assert.Empty(channel.DeclaredExchanges);
        }

        [Fact]
        public async Task WhenExistenceCheckFailsWithOtherReplyCode_Throws()
        {
            var channel = new DeclareCapturingChannel { PassiveDeclarationReplyCode = 403 };
            var creator = new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel));

            await Assert.ThrowsAsync<OperationInterruptedException>(() => creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller")], CancellationToken.None));

            Assert.Empty(channel.DeclaredQueues);
        }

        [Fact]
        public async Task ChecksExistenceOnSeparateChannelAndDisposesIt()
        {
            var channels = new List<DeclareCapturingChannel>();
            var creator = new RabbitMqMessagingTopologyCreator(new ChannelPerCallConnectionPool(new StreamConnection(() => CreateChannel(channels))));

            await creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller")], CancellationToken.None);

            Assert.Equal(2, channels.Count);
            Assert.Empty(channels[0].PassiveDeclarations);
            Assert.Equal(["ask-reply-caller"], channels[0].DeclaredQueues.Select(q => q.Queue));
            Assert.Equal(["ask-reply-caller"], channels[1].PassiveDeclarations);
            Assert.Empty(channels[1].DeclaredQueues);
            Assert.True(channels[1].WasDisposed);
        }

        [Fact]
        public async Task MissingReplyQueueFollowedByHandlerQueue_DeclaresBothOnMainChannel()
        {
            var channels = new List<DeclareCapturingChannel>();
            var creator = new RabbitMqMessagingTopologyCreator(new ChannelPerCallConnectionPool(new StreamConnection(() => CreateChannel(channels))));

            await creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller"), new FakeQueueDescription("ask")], CancellationToken.None);

            var mainChannel = channels[0];
            Assert.Contains(mainChannel.DeclaredQueues, q => q.Queue == "ask-reply-caller");
            Assert.Contains(mainChannel.DeclaredQueues, q => q.Queue == "ask");
            Assert.Contains(mainChannel.DeclaredQueues, q => q.Queue == "ask.retry");
            Assert.Equal(["ask.dlx"], mainChannel.DeclaredExchanges);
        }

        [Fact]
        public async Task HandlerQueueNextToReplyQueue_StillGetsClassicTopology()
        {
            var channel = new DeclareCapturingChannel();
            var creator = new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel));

            await creator.CreateTopology([new FakeReplyQueueDescription("ask-reply-caller"), new FakeQueueDescription("ask")], CancellationToken.None);

            Assert.Equal(["ask.dlx"], channel.DeclaredExchanges);
            Assert.Contains(channel.DeclaredQueues, q => q.Queue == "ask.retry");
            Assert.Contains(channel.DeclaredQueues, q => q.Queue == "ask.dead-letter");
        }
    }

    public class CreateTopologyForPartitionedStreamQueues
    {
        private static (DeclareCapturingChannel Channel, RabbitMqMessagingTopologyCreator Creator) Build(StreamQueueManifest streamQueueManifest, int brokerPartitionsBeforeDeclaration = 0)
        {
            var channel = new DeclareCapturingChannel();
            return (channel, new RabbitMqMessagingTopologyCreator(new StreamConnectionPool(channel, brokerPartitionsBeforeDeclaration), streamQueueManifest));
        }

        [Fact]
        public async Task WhenBrokerHasMorePartitionsThanDeclared_ThrowsWithBothCounts()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 2);
            var (_, creator) = Build(streamQueueManifest, brokerPartitionsBeforeDeclaration: 4);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None));

            Assert.Contains("orders", exception.Message);
            Assert.Contains("4 partition stream(s)", exception.Message);
            Assert.Contains("StreamPartitions(2)", exception.Message);
        }

        [Fact]
        public async Task WhenBrokerHasMorePartitionsThanDeclared_DeclaresOnlyTheDeclaredPartitions()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 2);
            var (channel, creator) = Build(streamQueueManifest, brokerPartitionsBeforeDeclaration: 4);

            await Assert.ThrowsAsync<InvalidOperationException>(() => creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None));

            Assert.Equal(["orders-0", "orders-1"], channel.DeclaredQueues.Select(q => q.Queue).OrderBy(q => q));
        }

        [Fact]
        public async Task WhenBrokerHasFewerPartitionsThanDeclared_CreatesTheMissingOnesAndDoesNotThrow()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 4);
            var (channel, creator) = Build(streamQueueManifest, brokerPartitionsBeforeDeclaration: 2);

            await creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None);

            Assert.Contains(channel.Bindings, b => b.Queue == "orders-3" && b.RoutingKey == "3");
        }

        [Fact]
        public async Task WhenBrokerPartitionCountMatchesDeclared_DoesNotThrow()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 3);
            var (_, creator) = Build(streamQueueManifest, brokerPartitionsBeforeDeclaration: 3);

            await creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None);
        }

        [Fact]
        public async Task DeclaresOnePartitionStreamPerPartition()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 3);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None);

            Assert.Equal(
                ["orders-0", "orders-1", "orders-2"],
                channel.DeclaredQueues.Select(q => q.Queue).OrderBy(q => q));
            Assert.All(channel.DeclaredQueues, q => Assert.Equal("stream", q.Arguments?["x-queue-type"]));
        }

        [Fact]
        public async Task DeclaresDirectExchangeNamedAfterTheQueue()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 2);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None);

            Assert.Contains("orders", channel.DeclaredExchanges);
        }

        [Fact]
        public async Task BindsEachPartitionStreamWithItsIndexAsRoutingKey()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", null, null, partitionCount: 2);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None);

            Assert.Contains(channel.Bindings, b => b.Queue == "orders-0" && b.Exchange == "orders" && b.RoutingKey == "0");
            Assert.Contains(channel.Bindings, b => b.Queue == "orders-1" && b.Exchange == "orders" && b.RoutingKey == "1");
        }

        [Fact]
        public async Task AppliesRetentionToEveryPartitionStream()
        {
            var streamQueueManifest = new StreamQueueManifest();
            streamQueueManifest.MarkAsStream("orders", 3600, null, partitionCount: 2);
            var (channel, creator) = Build(streamQueueManifest);

            await creator.CreateTopology([new FakeQueueDescription("orders")], CancellationToken.None);

            Assert.All(channel.DeclaredQueues, q => Assert.Equal("3600s", q.Arguments?["x-max-age"]));
        }
    }

    private sealed class DeclareCapturingChannel : ChannelStub
    {
        public List<(string Queue, IDictionary<string, object?>? Arguments)> DeclaredQueues { get; } = [];
        public List<string> DeclaredExchanges { get; } = [];
        public List<(string Queue, string Exchange, string RoutingKey)> Bindings { get; } = [];
        public HashSet<string> ExistingQueues { get; } = [];
        public List<string> PassiveDeclarations { get; } = [];
        public ushort PassiveDeclarationReplyCode { get; init; } = 404;

        public override Task<QueueDeclareOk> QueueDeclarePassiveAsync(string queue, CancellationToken cancellationToken = default)
        {
            PassiveDeclarations.Add(queue);

            if (ExistingQueues.Contains(queue))
                return Task.FromResult(new QueueDeclareOk(queue, 0, 0));

            throw new OperationInterruptedException(new ShutdownEventArgs(ShutdownInitiator.Peer, PassiveDeclarationReplyCode, $"no queue '{queue}'"));
        }

        public override Task ExchangeDeclareAsync(
            string exchange, string type, bool durable, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            DeclaredExchanges.Add(exchange);
            return Task.CompletedTask;
        }

        public override Task QueueBindAsync(
            string queue, string exchange, string routingKey,
            IDictionary<string, object?>? arguments = null, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            Bindings.Add((queue, exchange, routingKey));
            return Task.CompletedTask;
        }

        public override Task<QueueDeclareOk> QueueDeclareAsync(
            string queue, bool durable, bool exclusive, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            DeclaredQueues.Add((queue, arguments));
            return Task.FromResult(new QueueDeclareOk(queue, 0, 0));
        }
    }

    private sealed class StreamConnectionPool(DeclareCapturingChannel channel, int brokerPartitionsBeforeDeclaration = 0) : IRabbitMqConnectionPool
    {
        public Task<IConnection> GetPublisherConnection(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<IConnection> GetConsumerConnection(CancellationToken cancellationToken = default) => Task.FromResult<IConnection>(new StreamConnection(() => channel));

        public Task<global::RabbitMQ.Stream.Client.StreamSystem> GetStreamSystem(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<string[]> QueryStreamPartitions(string superStreamName, CancellationToken cancellationToken = default)
            => Task.FromResult(
                Enumerable.Range(0, brokerPartitionsBeforeDeclaration)
                    .Select(partition => RabbitMqMessagingTopologyCreator.PartitionStreamName(superStreamName, partition))
                    .Union(channel.Bindings.Where(b => b.Exchange == superStreamName).Select(b => b.Queue))
                    .ToArray());
    }

    private sealed class ChannelPerCallConnectionPool(StreamConnection connection) : IRabbitMqConnectionPool
    {
        public Task<IConnection> GetPublisherConnection(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<IConnection> GetConsumerConnection(CancellationToken cancellationToken = default) => Task.FromResult<IConnection>(connection);

        public Task<global::RabbitMQ.Stream.Client.StreamSystem> GetStreamSystem(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<string[]> QueryStreamPartitions(string superStreamName, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class StreamConnection(Func<IChannel> createChannel) : IConnection
    {
        public Task<IChannel> CreateChannelAsync(CreateChannelOptions? options = null, CancellationToken cancellationToken = default) => Task.FromResult(createChannel());

        public bool IsOpen => true;
        public int LocalPort => 0;
        public int RemotePort => 0;
        public ushort ChannelMax => 0;
        public IDictionary<string, object?> ClientProperties => new Dictionary<string, object?>();
        public ShutdownEventArgs? CloseReason => null;
        public AmqpTcpEndpoint Endpoint => throw new NotImplementedException();
        public uint FrameMax => 0;
        public TimeSpan Heartbeat => TimeSpan.Zero;
        public IProtocol Protocol => throw new NotImplementedException();
        public IDictionary<string, object?>? ServerProperties => null;
        public IEnumerable<ShutdownReportEntry> ShutdownReport => [];
        public string ClientProvidedName => string.Empty;

        public Task UpdateSecretAsync(string newSecret, string reason, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task CloseAsync(ushort reasonCode, string reasonText, TimeSpan timeout, bool abort, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync { add { } remove { } }
        public event AsyncEventHandler<ShutdownEventArgs>? ConnectionShutdownAsync { add { } remove { } }
        public event AsyncEventHandler<AsyncEventArgs>? RecoverySucceededAsync { add { } remove { } }
        public event AsyncEventHandler<ConnectionRecoveryErrorEventArgs>? ConnectionRecoveryErrorAsync { add { } remove { } }
        public event AsyncEventHandler<ConsumerTagChangedAfterRecoveryEventArgs>? ConsumerTagChangeAfterRecoveryAsync { add { } remove { } }
        public event AsyncEventHandler<QueueNameChangedAfterRecoveryEventArgs>? QueueNameChangedAfterRecoveryAsync { add { } remove { } }
        public event AsyncEventHandler<RecoveringConsumerEventArgs>? RecoveringConsumerAsync { add { } remove { } }
        public event AsyncEventHandler<ConnectionBlockedEventArgs>? ConnectionBlockedAsync { add { } remove { } }
        public event AsyncEventHandler<AsyncEventArgs>? ConnectionUnblockedAsync { add { } remove { } }

        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private record FakeQueueDescription(string Name) : IQueueDescription
    {
        public TimeSpan DefaultMessageTimeToLive => TimeSpan.FromDays(1);
        public bool DeadLetterOnMessageExpiration => true;
        public TimeSpan LockDuration => TimeSpan.FromMinutes(5);
        public bool RequiresSession => false;
    }

    private record FakeReplyQueueDescription(string Name) : IReplyQueueDescription
    {
        public TimeSpan DefaultMessageTimeToLive => TimeSpan.FromDays(1);
        public bool DeadLetterOnMessageExpiration => false;
        public TimeSpan LockDuration => TimeSpan.FromMinutes(5);
        public bool RequiresSession => false;
    }

    private sealed class SpyConnectionPool(TopologyChannel channel) : IRabbitMqConnectionPool
    {
        public CancellationToken ReceivedCancellationToken { get; private set; }
        public SpyConnection Connection { get; } = new(channel);

        public Task<IConnection> GetPublisherConnection(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IConnection> GetConsumerConnection(CancellationToken cancellationToken = default)
        {
            ReceivedCancellationToken = cancellationToken;
            return Task.FromResult<IConnection>(Connection);
        }

        public Task<global::RabbitMQ.Stream.Client.StreamSystem> GetStreamSystem(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<string[]> QueryStreamPartitions(string superStreamName, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }
    }

    private sealed class SpyConnection(TopologyChannel channel) : IConnection
    {
        public CancellationToken ReceivedCancellationToken { get; private set; }

        public Task<IChannel> CreateChannelAsync(CreateChannelOptions? options = null, CancellationToken cancellationToken = default)
        {
            ReceivedCancellationToken = cancellationToken;
            return Task.FromResult<IChannel>(channel);
        }

        public bool IsOpen => true;
        public int LocalPort => 0;
        public int RemotePort => 0;
        public ushort ChannelMax => 0;
        public IDictionary<string, object?> ClientProperties => new Dictionary<string, object?>();
        public ShutdownEventArgs? CloseReason => null;
        public AmqpTcpEndpoint Endpoint => throw new NotImplementedException();
        public uint FrameMax => 0;
        public TimeSpan Heartbeat => TimeSpan.Zero;
        public IProtocol Protocol => throw new NotImplementedException();
        public IDictionary<string, object?>? ServerProperties => null;
        public IEnumerable<ShutdownReportEntry> ShutdownReport => [];
        public string ClientProvidedName => string.Empty;

        public Task UpdateSecretAsync(string newSecret, string reason, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task CloseAsync(ushort reasonCode, string reasonText, TimeSpan timeout, bool abort, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public event AsyncEventHandler<CallbackExceptionEventArgs>? CallbackExceptionAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<ShutdownEventArgs>? ConnectionShutdownAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<AsyncEventArgs>? RecoverySucceededAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<ConnectionRecoveryErrorEventArgs>? ConnectionRecoveryErrorAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<ConsumerTagChangedAfterRecoveryEventArgs>? ConsumerTagChangeAfterRecoveryAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<QueueNameChangedAfterRecoveryEventArgs>? QueueNameChangedAfterRecoveryAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<RecoveringConsumerEventArgs>? RecoveringConsumerAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<ConnectionBlockedEventArgs>? ConnectionBlockedAsync
        {
            add { }
            remove { }
        }

        public event AsyncEventHandler<AsyncEventArgs>? ConnectionUnblockedAsync
        {
            add { }
            remove { }
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TopologyChannel : ChannelStub
    {
        public List<CancellationToken> ReceivedCancellationTokens { get; } = [];

        public override Task ExchangeDeclareAsync(
            string exchange, string type, bool durable, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            ReceivedCancellationTokens.Add(cancellationToken);
            return Task.CompletedTask;
        }

        public override Task<QueueDeclareOk> QueueDeclareAsync(
            string queue, bool durable, bool exclusive, bool autoDelete,
            IDictionary<string, object?>? arguments = null, bool passive = false, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            ReceivedCancellationTokens.Add(cancellationToken);
            return Task.FromResult(new QueueDeclareOk(queue, 0, 0));
        }

        public override Task QueueBindAsync(
            string queue, string exchange, string routingKey,
            IDictionary<string, object?>? arguments = null, bool noWait = false,
            CancellationToken cancellationToken = default)
        {
            ReceivedCancellationTokens.Add(cancellationToken);
            return Task.CompletedTask;
        }
    }
}
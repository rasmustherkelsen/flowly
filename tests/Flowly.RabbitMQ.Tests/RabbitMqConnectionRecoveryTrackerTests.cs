using Flowly.RabbitMQ.Tests.Fakes;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqConnectionRecoveryTrackerTests
{
    public class IsRecovering
    {
        [Fact]
        public void BeforeAnyShutdown_IsFalse()
        {
            var rabbitMqConnectionRecoveryTracker = new RabbitMqConnectionRecoveryTracker(new FakeConnection(new ChannelStub()));

            Assert.False(rabbitMqConnectionRecoveryTracker.IsRecovering);
        }

        [Theory]
        [InlineData(ShutdownInitiator.Peer)]
        [InlineData(ShutdownInitiator.Library)]
        public async Task AfterAShutdownNotInitiatedByTheApplication_IsTrue(ShutdownInitiator initiator)
        {
            var connection = new FakeConnection(new ChannelStub());
            var rabbitMqConnectionRecoveryTracker = new RabbitMqConnectionRecoveryTracker(connection);

            await connection.RaiseConnectionShutdown(new ShutdownEventArgs(initiator, 320, "CONNECTION_FORCED"));

            Assert.True(rabbitMqConnectionRecoveryTracker.IsRecovering);
        }

        [Fact]
        public async Task AfterAShutdownInitiatedByTheApplication_IsFalse()
        {
            var connection = new FakeConnection(new ChannelStub());
            var rabbitMqConnectionRecoveryTracker = new RabbitMqConnectionRecoveryTracker(connection);

            await connection.RaiseConnectionShutdown(new ShutdownEventArgs(ShutdownInitiator.Application, 200, "Goodbye"));

            Assert.False(rabbitMqConnectionRecoveryTracker.IsRecovering);
        }

        [Fact]
        public async Task AfterRecoverySucceeded_IsFalse()
        {
            var connection = new FakeConnection(new ChannelStub());
            var rabbitMqConnectionRecoveryTracker = new RabbitMqConnectionRecoveryTracker(connection);
            await connection.RaiseConnectionShutdown(new ShutdownEventArgs(ShutdownInitiator.Peer, 320, "CONNECTION_FORCED"));

            await connection.RaiseRecoverySucceeded();

            Assert.False(rabbitMqConnectionRecoveryTracker.IsRecovering);
        }

        [Fact]
        public async Task AfterASecondShutdownFollowingRecovery_IsTrueAgain()
        {
            var connection = new FakeConnection(new ChannelStub());
            var rabbitMqConnectionRecoveryTracker = new RabbitMqConnectionRecoveryTracker(connection);
            await connection.RaiseConnectionShutdown(new ShutdownEventArgs(ShutdownInitiator.Peer, 320, "CONNECTION_FORCED"));
            await connection.RaiseRecoverySucceeded();

            await connection.RaiseConnectionShutdown(new ShutdownEventArgs(ShutdownInitiator.Library, 541, "Unexpected Exception"));

            Assert.True(rabbitMqConnectionRecoveryTracker.IsRecovering);
        }
    }
}

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqHandlerConcurrencyLimitTests
{
    public class TryEnter
    {
        [Fact]
        public async Task BelowTheLimit_EntersAtOnce()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(2);

            Assert.True(await limit.TryEnter(CancellationToken.None));
            Assert.True(await limit.TryEnter(CancellationToken.None));
        }

        [Fact]
        public async Task AtTheLimit_WaitsUntilAnotherExits()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(1);
            await limit.TryEnter(CancellationToken.None);

            var waiting = limit.TryEnter(CancellationToken.None);

            Assert.False(waiting.IsCompleted);

            limit.Exit();

            Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task WithZeroMaxConcurrentCalls_AllowsOne()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(0);
            await limit.TryEnter(CancellationToken.None);

            Assert.False(limit.TryEnter(CancellationToken.None).IsCompleted);
        }

        [Fact]
        public async Task WhenCancelledWhileWaiting_ReturnsFalse()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(1);
            await limit.TryEnter(CancellationToken.None);
            using var cancellation = new CancellationTokenSource();

            var waiting = limit.TryEnter(cancellation.Token);
            await cancellation.CancelAsync();

            Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task WhenCancelledWhileWaiting_DoesNotTakeASlot()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(1);
            await limit.TryEnter(CancellationToken.None);
            using var cancellation = new CancellationTokenSource();
            var cancelled = limit.TryEnter(cancellation.Token);
            await cancellation.CancelAsync();
            await cancelled.WaitAsync(TimeSpan.FromSeconds(10));

            limit.Exit();

            Assert.True(await limit.TryEnter(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task WhenStoppedWhileWaiting_ReturnsFalse()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(1);
            await limit.TryEnter(CancellationToken.None);

            var waiting = limit.TryEnter(CancellationToken.None);
            limit.Stop();

            Assert.False(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task AfterStopWithAFreeSlot_Enters()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(1);
            limit.Stop();

            Assert.True(await limit.TryEnter(CancellationToken.None));
        }
    }

    public class Stop
    {
        [Fact]
        public async Task ReleasesEveryWaiter()
        {
            var limit = new RabbitMqHandlerConcurrencyLimit(1);
            await limit.TryEnter(CancellationToken.None);
            var firstWaiting = limit.TryEnter(CancellationToken.None);
            var secondWaiting = limit.TryEnter(CancellationToken.None);

            limit.Stop();
            var entered = await Task.WhenAll(firstWaiting, secondWaiting).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal([false, false], entered);
        }
    }
}

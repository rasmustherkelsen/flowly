using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.Services;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.Tests.Fakes;
using Microsoft.Extensions.Logging;

namespace Flowly.DeadLetters.Tests.BackgroundServices;

public class DeadLetterIngestionHealthBackgroundServiceTests
{
    public class ExecuteAsync
    {
        [Fact]
        public async Task DuringALongOutage_LogsOneExceptionSparseRemindersAndTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var checks = 0;
            var healthChecker = new CallbackHealthChecker(() =>
            {
                virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
                checks++;

                if (checks <= 11)
                    throw new InvalidOperationException("no database");

                cts.Cancel();
            });
            var fakeLogger = new FakeLogger<DeadLetterIngestionHealthBackgroundService>();
            var deadLetterIngestionHealthBackgroundService = new TestableHealthService(
                new DeadLetterIngestionHealthSettings(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)),
                healthChecker,
                fakeLogger)
            {
                TimeProvider = virtualTimeProvider
            };

            var execution = deadLetterIngestionHealthBackgroundService.ExecuteAsync(cts.Token);
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);

            Assert.Equal([LogLevel.Error, LogLevel.Warning, LogLevel.Warning, LogLevel.Information], fakeLogger.Messages.Select(message => message.Level));
            Assert.Single(fakeLogger.Messages, message => message.Exception is InvalidOperationException);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailingCheck_EndsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var healthChecker = new CallbackHealthChecker(() =>
            {
                cts.Cancel();
                throw new InvalidOperationException("no database");
            });
            var fakeLogger = new FakeLogger<DeadLetterIngestionHealthBackgroundService>();
            var deadLetterIngestionHealthBackgroundService = new TestableHealthService(
                new DeadLetterIngestionHealthSettings(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)),
                healthChecker,
                fakeLogger)
            {
                TimeProvider = virtualTimeProvider
            };

            var execution = deadLetterIngestionHealthBackgroundService.ExecuteAsync(cts.Token);
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);

            Assert.Empty(fakeLogger.Messages);
        }
    }

    private sealed class TestableHealthService(
        DeadLetterIngestionHealthSettings healthSettings,
        IDeadLetterIngestionHealthChecker healthChecker,
        ILogger<DeadLetterIngestionHealthBackgroundService> logger)
        : DeadLetterIngestionHealthBackgroundService(healthSettings, healthChecker, logger)
    {
        public new Task ExecuteAsync(CancellationToken cancellationToken) => base.ExecuteAsync(cancellationToken);
    }

    private sealed class CallbackHealthChecker(Action onCheckAll) : IDeadLetterIngestionHealthChecker
    {
        public Task CheckAll(CancellationToken cancellationToken)
        {
            onCheckAll();

            return Task.CompletedTask;
        }
    }
}

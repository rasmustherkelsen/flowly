using Flowly.DeadLetters.BackgroundServices;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Telemetry;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.DeadLetters.Tests.Telemetry;
using Flowly.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flowly.DeadLetters.Tests.BackgroundServices;

public class DeadLetterCleanupBackgroundServiceTests
{
    [Collection(TelemetryTestCollection.Name)]
    public class RunCleanup
    {
        [Fact]
        public async Task WhenNeitherRetentionOptionIsSet_DoesNotDeleteOrRecordAnything()
        {
            var repository = new FakeDeadLetterRepository
            {
                RequeuedOlderThanCountToReturn = 5,
                PendingOlderThanToReturn = [BuildDeadLetter("msg-1")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(new DeadLetterTrackingOptions(), cleanupInstrumentation, operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Null(cleanupInstrumentation.RequeuedPurgedCount);
            Assert.Null(cleanupInstrumentation.PendingPurgedCount);
            Assert.Empty(operationInstrumentation.Discarded);
        }

        [Fact]
        public async Task WhenOnlyDeleteDeadLetteredMessagesAfterIsSet_RecordsPendingPurgedOnly()
        {
            var repository = new FakeDeadLetterRepository
            {
                PendingOlderThanToReturn = [BuildDeadLetter("msg-1"), BuildDeadLetter("msg-2"), BuildDeadLetter("msg-3")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(
                new DeadLetterTrackingOptions { DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30) },
                cleanupInstrumentation,
                operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal(3, cleanupInstrumentation.PendingPurgedCount);
            Assert.Null(cleanupInstrumentation.RequeuedPurgedCount);
        }

        [Fact]
        public async Task WhenOnlyDeleteRequeuedMessagesAfterIsSet_RecordsRequeuedPurgedOnly()
        {
            var repository = new FakeDeadLetterRepository { RequeuedOlderThanCountToReturn = 4 };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(
                new DeadLetterTrackingOptions { DeleteRequeuedMessagesAfter = TimeSpan.FromDays(7) },
                cleanupInstrumentation,
                operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal(4, cleanupInstrumentation.RequeuedPurgedCount);
            Assert.Null(cleanupInstrumentation.PendingPurgedCount);
            Assert.Empty(operationInstrumentation.Discarded);
        }

        [Fact]
        public async Task WithBothOptionsSetAndNothingToDelete_DoesNotRecordAnything()
        {
            var repository = new FakeDeadLetterRepository
            {
                RequeuedOlderThanCountToReturn = 0,
                PendingOlderThanToReturn = []
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(new DeadLetterTrackingOptions
            {
                DeleteRequeuedMessagesAfter = TimeSpan.FromDays(7),
                DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30)
            }, cleanupInstrumentation, operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Null(cleanupInstrumentation.RequeuedPurgedCount);
            Assert.Null(cleanupInstrumentation.PendingPurgedCount);
            Assert.Empty(operationInstrumentation.Discarded);
        }

        [Fact]
        public async Task WithBothOptionsSetAndRowsDeleted_RecordsBothCounts()
        {
            var repository = new FakeDeadLetterRepository
            {
                RequeuedOlderThanCountToReturn = 2,
                PendingOlderThanToReturn = [BuildDeadLetter("msg-1"), BuildDeadLetter("msg-2"), BuildDeadLetter("msg-3"),
                    BuildDeadLetter("msg-4"), BuildDeadLetter("msg-5"), BuildDeadLetter("msg-6")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(new DeadLetterTrackingOptions
            {
                DeleteRequeuedMessagesAfter = TimeSpan.FromDays(7),
                DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30)
            }, cleanupInstrumentation, operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal(2, cleanupInstrumentation.RequeuedPurgedCount);
            Assert.Equal(6, cleanupInstrumentation.PendingPurgedCount);
        }

        [Fact]
        public async Task WithExpiredPendingDeadLetters_PurgesInBoundedBatchesUntilNoneRemain()
        {
            var repository = new FakeDeadLetterRepository
            {
                PendingOlderThanToReturn = [BuildDeadLetter("msg-1")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(new DeadLetterTrackingOptions
            {
                DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30)
            }, cleanupInstrumentation, new FakeDeadLetterOperationInstrumentation());

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal([500, 500], repository.PendingOlderThanBatchSizes);
        }

        [Fact]
        public async Task WithExpiredPendingDeadLetters_RecordsDiscardPerMessageWithExpiredReason()
        {
            var repository = new FakeDeadLetterRepository
            {
                PendingOlderThanToReturn = [BuildDeadLetter("msg-1", "orders"), BuildDeadLetter("msg-2", "orders")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(
                new DeadLetterTrackingOptions { DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30) },
                cleanupInstrumentation,
                operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal(2, operationInstrumentation.Discarded.Count);
            Assert.All(operationInstrumentation.Discarded, discard => Assert.Equal(DeadLetterDiscardReason.Expired, discard.Reason));
            Assert.Contains(operationInstrumentation.DiscardStarted, started => started is ("orders", "msg-1"));
            Assert.Contains(operationInstrumentation.DiscardStarted, started => started is ("orders", "msg-2"));
        }

        [Fact]
        public async Task WithExpiredPendingDeadLetters_WhenRecordingThrowsForOneMessage_StillRecordsRemainingDiscards()
        {
            var repository = new FakeDeadLetterRepository
            {
                PendingOlderThanToReturn = [BuildDeadLetter("msg-1", "orders"), BuildDeadLetter("msg-2", "orders"), BuildDeadLetter("msg-3", "orders")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var operationInstrumentation = new FakeDeadLetterOperationInstrumentation();
            operationInstrumentation.MessageIdsToThrowFor.Add("msg-2");
            var deadLetterCleanupBackgroundService = BuildService(
                new DeadLetterTrackingOptions { DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30) },
                cleanupInstrumentation,
                operationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal(2, operationInstrumentation.Discarded.Count);
            Assert.Contains(operationInstrumentation.DiscardStarted, started => started is ("orders", "msg-1"));
            Assert.Contains(operationInstrumentation.DiscardStarted, started => started is ("orders", "msg-3"));
            Assert.DoesNotContain(operationInstrumentation.DiscardStarted, started => started is ("orders", "msg-2"));
        }

        [Theory]
        [InlineData(SpanAvailability.Started)]
        [InlineData(SpanAvailability.NoListener)]
        [InlineData(SpanAvailability.DroppedInsideHandlerSpan)]
        public async Task ForAnExpiredDeadLetter_SetsSuccessOnlyOnTheSpanStartedForTheDiscard(SpanAvailability spanAvailability)
        {
            using var spanScenario = new SpanScenario(spanAvailability);
            using var deadLetterOperationInstrumentation = new DeadLetterOperationInstrumentation();
            var deadLetterCleanupBackgroundService = BuildService(
                new DeadLetterTrackingOptions { DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30) },
                new FakeDeadLetterCleanupInstrumentation(),
                deadLetterOperationInstrumentation);

            await deadLetterCleanupBackgroundService.RunCleanup(
                new FakeDeadLetterRepository { PendingOlderThanToReturn = [BuildDeadLetter("msg-1")] },
                CancellationToken.None);

            spanScenario.AssertOutcome("flowly.deadletter.discard test-queue", "success");
        }

        [Fact]
        public async Task WhenDeletingRequeuedFails_StillPurgesExpiredPendingAndLogsOnlyThatStep()
        {
            var repository = new ThrowingCleanupRepository
            {
                OnDeleteRequeued = () => throw new InvalidOperationException("no database"),
                PendingToReturn = [BuildDeadLetter("msg-1"), BuildDeadLetter("msg-2")]
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();
            var deadLetterCleanupBackgroundService = BuildService(
                AllOptions,
                cleanupInstrumentation,
                new FakeDeadLetterOperationInstrumentation(),
                fakeLogger);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Null(cleanupInstrumentation.RequeuedPurgedCount);
            Assert.Equal(2, cleanupInstrumentation.PendingPurgedCount);
            var message = Assert.Single(fakeLogger.Messages);
            Assert.Equal(LogLevel.Error, message.Level);
            Assert.IsType<InvalidOperationException>(message.Exception);
            Assert.Contains("deleting requeued dead letters", message.Message);
        }

        [Fact]
        public async Task WhenDeletingExpiredPendingFails_StillDeletesRequeuedAndLogsOnlyThatStep()
        {
            var repository = new ThrowingCleanupRepository
            {
                RequeuedCountToReturn = 3,
                OnDeletePending = () => throw new InvalidOperationException("no database")
            };
            var cleanupInstrumentation = new FakeDeadLetterCleanupInstrumentation();
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();
            var deadLetterCleanupBackgroundService = BuildService(
                AllOptions,
                cleanupInstrumentation,
                new FakeDeadLetterOperationInstrumentation(),
                fakeLogger);

            await deadLetterCleanupBackgroundService.RunCleanup(repository, CancellationToken.None);

            Assert.Equal(3, cleanupInstrumentation.RequeuedPurgedCount);
            Assert.Null(cleanupInstrumentation.PendingPurgedCount);
            var message = Assert.Single(fakeLogger.Messages);
            Assert.Equal(LogLevel.Error, message.Level);
            Assert.IsType<InvalidOperationException>(message.Exception);
            Assert.Contains("deleting expired pending dead letters", message.Message);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailingStep_SkipsTheOtherStepWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var pendingCalled = false;
            var repository = new ThrowingCleanupRepository
            {
                OnDeleteRequeued = () =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("no database");
                },
                OnDeletePending = () =>
                {
                    pendingCalled = true;

                    return [];
                }
            };
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();
            var deadLetterCleanupBackgroundService = BuildService(
                AllOptions,
                new FakeDeadLetterCleanupInstrumentation(),
                new FakeDeadLetterOperationInstrumentation(),
                fakeLogger);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deadLetterCleanupBackgroundService.RunCleanup(repository, cts.Token));

            Assert.False(pendingCalled);
            Assert.Empty(fakeLogger.Messages);
        }
    }

    public class ExecuteAsync
    {
        [Fact]
        public async Task WhenARunFails_RunsAgainOnTheNextTickAndLogsTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var runs = 0;
            var repository = new ThrowingCleanupRepository
            {
                OnDeleteRequeued = () =>
                {
                    virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

                    if (++runs <= 2)
                        throw new InvalidOperationException("no database");

                    if (runs == 4)
                        cts.Cancel();

                    return 0;
                }
            };
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();

            await Run(BuildCleanup(repository, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal(4, runs);
            Assert.Equal([LogLevel.Error, LogLevel.Information], fakeLogger.Messages.Select(message => message.Level));
        }

        [Fact]
        public async Task WhenTheRepositoryCannotBeResolved_RunsAgainOnTheNextTickAndLogsTheRecovery()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var resolutions = 0;
            var services = new ServiceCollection();
            services.AddScoped<IDeadLetterRepository>(_ =>
            {
                virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

                if (++resolutions == 1)
                    throw new InvalidOperationException("no repository");

                if (resolutions == 3)
                    cts.Cancel();

                return new FakeDeadLetterRepository();
            });
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();

            await Run(BuildCleanup(services, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal(3, resolutions);
            Assert.Equal([LogLevel.Error, LogLevel.Information], fakeLogger.Messages.Select(message => message.Level));
            Assert.Single(fakeLogger.Messages, message => message.Exception is InvalidOperationException);
        }

        [Fact]
        public async Task DuringALongOutage_LogsOneExceptionPerStepAndSparseReminders()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var runs = 0;
            var repository = new ThrowingCleanupRepository
            {
                OnDeleteRequeued = () =>
                {
                    virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));
                    runs++;
                    throw new InvalidOperationException("no database");
                },
                OnDeletePending = () =>
                {
                    if (runs == 11)
                        cts.Cancel();

                    throw new InvalidOperationException("no database");
                }
            };
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();

            await Run(BuildCleanup(repository, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.Equal(2, fakeLogger.Messages.Count(message => message.Exception is InvalidOperationException));
            Assert.Equal(3, fakeLogger.Messages.Count(message => message.Level == LogLevel.Warning));
            Assert.Equal(5, fakeLogger.Messages.Count);
        }

        [Fact]
        public async Task WhenCancelledDuringAFailingStep_EndsWithoutLogging()
        {
            using var cts = new CancellationTokenSource();
            var virtualTimeProvider = new VirtualTimeProvider();
            var pendingCalled = false;
            var repository = new ThrowingCleanupRepository
            {
                OnDeleteRequeued = () =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("no database");
                },
                OnDeletePending = () =>
                {
                    pendingCalled = true;

                    return [];
                }
            };
            var fakeLogger = new FakeLogger<DeadLetterCleanupBackgroundService>();

            await Run(BuildCleanup(repository, fakeLogger, virtualTimeProvider), virtualTimeProvider, cts.Token);

            Assert.False(pendingCalled);
            Assert.Empty(fakeLogger.Messages);
        }

        private static async Task Run(TestableCleanup testableCleanup, VirtualTimeProvider virtualTimeProvider, CancellationToken cancellationToken)
        {
            var execution = testableCleanup.ExecuteAsync(cancellationToken);
            virtualTimeProvider.Advance(TimeSpan.FromMinutes(1));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        }

        private static TestableCleanup BuildCleanup(IDeadLetterRepository repository, ILogger<DeadLetterCleanupBackgroundService> logger, VirtualTimeProvider virtualTimeProvider)
            => BuildCleanup(new ServiceCollection().AddSingleton(repository), logger, virtualTimeProvider);

        private static TestableCleanup BuildCleanup(IServiceCollection services, ILogger<DeadLetterCleanupBackgroundService> logger, VirtualTimeProvider virtualTimeProvider)
            => new(
                services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
                Options.Create(AllOptions),
                new FakeDeadLetterCleanupInstrumentation(),
                new FakeDeadLetterOperationInstrumentation(),
                logger)
            {
                TimeProvider = virtualTimeProvider
            };
    }

    private static readonly DeadLetterTrackingOptions AllOptions = new()
    {
        DeleteRequeuedMessagesAfter = TimeSpan.FromDays(7),
        DeleteDeadLetteredMessagesAfter = TimeSpan.FromDays(30)
    };

    private static DeadLetterCleanupBackgroundService BuildService(
        DeadLetterTrackingOptions opts,
        FakeDeadLetterCleanupInstrumentation cleanupInstrumentation,
        IDeadLetterOperationInstrumentation operationInstrumentation,
        ILogger<DeadLetterCleanupBackgroundService>? logger = null)
    {
        return new DeadLetterCleanupBackgroundService(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Options.Create(opts),
            cleanupInstrumentation,
            operationInstrumentation,
            logger ?? NullLogger<DeadLetterCleanupBackgroundService>.Instance);
    }

    private static PurgedDeadLetter BuildDeadLetter(string messageId, string queueName = "test-queue")
    {
        return new PurgedDeadLetter(messageId, queueName, "{}");
    }

    private sealed class TestableCleanup(
        IServiceScopeFactory serviceScopeFactory,
        IOptions<DeadLetterTrackingOptions> options,
        IDeadLetterCleanupInstrumentation cleanupInstrumentation,
        IDeadLetterOperationInstrumentation operationInstrumentation,
        ILogger<DeadLetterCleanupBackgroundService> logger)
        : DeadLetterCleanupBackgroundService(serviceScopeFactory, options, cleanupInstrumentation, operationInstrumentation, logger)
    {
        public new Task ExecuteAsync(CancellationToken cancellationToken) => base.ExecuteAsync(cancellationToken);
    }

    private sealed class ThrowingCleanupRepository : FakeDeadLetterRepository, IDeadLetterRepository
    {
        private bool _pendingReturned;

        public Func<int>? OnDeleteRequeued { get; set; }

        public Func<IReadOnlyCollection<PurgedDeadLetter>>? OnDeletePending { get; set; }

        public int RequeuedCountToReturn { get; set; }

        public IReadOnlyCollection<PurgedDeadLetter> PendingToReturn { get; set; } = [];

        public new Task<int> DeleteRequeuedOlderThan(TimeSpan age, CancellationToken cancellationToken = default)
            => Task.FromResult(OnDeleteRequeued is not null ? OnDeleteRequeued() : RequeuedCountToReturn);

        public new Task<IReadOnlyCollection<PurgedDeadLetter>> DeletePendingOlderThan(TimeSpan age, int batchSize, CancellationToken cancellationToken = default)
        {
            if (OnDeletePending is not null)
                return Task.FromResult(OnDeletePending());

            if (_pendingReturned)
                return Task.FromResult<IReadOnlyCollection<PurgedDeadLetter>>([]);

            _pendingReturned = true;

            return Task.FromResult(PendingToReturn);
        }
    }
}

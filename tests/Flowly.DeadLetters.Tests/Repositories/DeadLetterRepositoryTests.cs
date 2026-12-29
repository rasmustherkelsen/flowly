using Flowly.DeadLetters.DatabaseModel;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.DeadLetters.Tests.Helpers;
using Flowly.Transport;
using Microsoft.EntityFrameworkCore;

namespace Flowly.DeadLetters.Tests.Repositories;

public class DeadLetterRepositoryTests
{
    private static DateTimeOffset TruncateToMillisecond(DateTimeOffset value)
        => new(value.Ticks / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, value.Offset);

    private static readonly DateTimeOffset Baseline = new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);

    private static async Task Seed(SqliteDbContextFactory factory, params DeadLetter[] deadLetters)
    {
        await using var context = await factory.CreateDbContextAsync();
        context.DeadLetters.AddRange(deadLetters);
        await context.SaveChangesAsync();
    }

    private static DeadLetter Build(
        string messageId,
        int minutes = 0,
        string queueName = "orders",
        string? subscriptionName = null,
        DeadLetterStatus status = DeadLetterStatus.Pending,
        string? providerName = "primary")
        => new()
        {
            MessageId = messageId,
            ProviderName = providerName,
            QueueName = queueName,
            SubscriptionName = subscriptionName,
            MessageBody = "{}",
            MessageProperties = "{}",
            DeadLetteredAt = Baseline.AddMinutes(minutes),
            Status = status
        };

    private static DeadLetter[] BuildMany(int count)
        => Enumerable.Range(0, count).Select(index => Build($"msg-{index:D4}", index)).ToArray();

    public class SaveBatch
    {
        [Fact]
        public async Task StoresTheProviderName()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "secondary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal("secondary", (await context.DeadLetters.SingleAsync()).ProviderName);
        }

        [Fact]
        public async Task RaisesAnEventOnlyForNewDeadLetters()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterEvents = new FakeDeadLetterEvents();
            var deadLetterRepository = new DeadLetterRepository(factory, deadLetterEvents);
            await deadLetterRepository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await deadLetterRepository.SaveBatch(
                [
                    new FakeDeadLetterMessage { MessageId = "msg-1" },
                    new FakeDeadLetterMessage { MessageId = "msg-2" },
                ],
                "primary",
                "orders");

            Assert.Equal(["msg-1", "msg-2"], deadLetterEvents.Recorded.Select(r => r.MessageId));
            var recorded = deadLetterEvents.Recorded[1];
            Assert.Equal("primary", recorded.ProviderName);
            Assert.Equal("orders", recorded.QueueName);
            Assert.Null(recorded.SubscriptionName);
        }

        [Fact]
        public async Task SameQueueNameOnTwoProviders_KeepsBothSetsApart()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-2" }], "secondary", "orders");

            var secondary = await repository.Query(new DeadLetterQuery { ProviderName = "secondary", QueueName = "orders" });
            Assert.Equal("msg-2", Assert.Single(secondary.Items).MessageId);
            Assert.Equal("secondary", secondary.Items[0].ProviderName);
        }

        [Fact]
        public async Task WithRequeuedDeadLetterId_DeletesSupersededRequeuedRecord()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("msg-1", status: DeadLetterStatus.Requeued));
            var requeuedFailure = new FakeDeadLetterMessage
            {
                MessageId = "msg-2",
                ApplicationProperties = new Dictionary<string, object> { [FlowlyMessageProperties.RequeuedDeadLetterId] = "msg-1" }
            };

            await repository.SaveBatch([requeuedFailure], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var remaining = await context.DeadLetters.ToListAsync();
            var stored = Assert.Single(remaining);
            Assert.Equal("msg-2", stored.MessageId);
            Assert.Equal(DeadLetterStatus.Pending, stored.Status);
        }

        [Fact]
        public async Task WithRequeuedDeadLetterIdReferencingPendingRecord_DoesNotDeletePendingRecord()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("msg-1", status: DeadLetterStatus.Pending));
            var incoming = new FakeDeadLetterMessage
            {
                MessageId = "msg-2",
                ApplicationProperties = new Dictionary<string, object> { [FlowlyMessageProperties.RequeuedDeadLetterId] = "msg-1" }
            };

            await repository.SaveBatch([incoming], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var ids = await context.DeadLetters.Select(d => d.MessageId).OrderBy(id => id).ToListAsync();
            Assert.Equal(["msg-1", "msg-2"], ids);
        }

        [Fact]
        public async Task PersistsNewMessages()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1", RawBody = "hello" }], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal("orders", deadLetter.QueueName);
            Assert.Equal("hello", deadLetter.MessageBody);
            Assert.Null(deadLetter.SubscriptionName);
        }

        [Fact]
        public async Task SkipsMessagesThatAlreadyExist()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }, new FakeDeadLetterMessage { MessageId = "msg-2" }], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var count = await context.DeadLetters.CountAsync(d => d.MessageId == "msg-1");
            Assert.Equal(1, count);
            Assert.True(await context.DeadLetters.AnyAsync(d => d.MessageId == "msg-2"));
        }

        [Fact]
        public async Task DeduplicatesWithinTheSameBatch()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }, new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var count = await context.DeadLetters.CountAsync(d => d.MessageId == "msg-1");
            Assert.Equal(1, count);
        }

        [Fact]
        public async Task WithBlankMessageIdsInSameBatch_PersistsEachMessageUnderDistinctGeneratedIds()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterEvents = new FakeDeadLetterEvents();
            var deadLetterRepository = new DeadLetterRepository(factory, deadLetterEvents);

            await deadLetterRepository.SaveBatch(
                [
                    new FakeDeadLetterMessage { MessageId = string.Empty, RawBody = "first" },
                    new FakeDeadLetterMessage { MessageId = "   ", RawBody = "second" }
                ],
                "primary",
                "orders");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetters = await context.DeadLetters.ToListAsync();
            Assert.Equal(2, deadLetters.Count);
            Assert.All(deadLetters, d => Assert.True(Guid.TryParse(d.MessageId, out _)));
            Assert.Equal(2, deadLetters.Select(d => d.MessageId).Distinct().Count());
            Assert.Equal(["first", "second"], deadLetters.Select(d => d.MessageBody).Order());
            Assert.Equal(2, deadLetterEvents.Recorded.Count);
        }

        [Fact]
        public async Task WithBlankMessageIdsAcrossBatches_PersistsEachMessageWithoutColliding()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterEvents = new FakeDeadLetterEvents();
            var deadLetterRepository = new DeadLetterRepository(factory, deadLetterEvents);

            await deadLetterRepository.SaveBatch([new FakeDeadLetterMessage { MessageId = string.Empty, RawBody = "first" }], "primary", "orders");
            await deadLetterRepository.SaveBatch([new FakeDeadLetterMessage { MessageId = string.Empty, RawBody = "second" }], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetters = await context.DeadLetters.ToListAsync();
            Assert.Equal(2, deadLetters.Count);
            Assert.All(deadLetters, d => Assert.True(Guid.TryParse(d.MessageId, out _)));
            Assert.Equal(["first", "second"], deadLetters.Select(d => d.MessageBody).Order());
            Assert.Equal(2, deadLetterEvents.Recorded.Count);
        }

        [Fact]
        public async Task StoresApplicationPropertiesAsJson()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var message = new FakeDeadLetterMessage
            {
                MessageId = "msg-1",
                ApplicationProperties = new Dictionary<string, object> { ["source"] = "orders-api" }
            };

            await repository.SaveBatch([message], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Contains("orders-api", deadLetter.MessageProperties);
        }

        [Fact]
        public async Task StoresDeadLetterReasonAndErrorDescription()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var message = new FakeDeadLetterMessage
            {
                MessageId = "msg-1",
                DeadLetterReason = "MaxDeliveryCountExceeded",
                DeadLetterErrorDescription = "Exceeded max delivery count"
            };

            await repository.SaveBatch([message], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal("MaxDeliveryCountExceeded", deadLetter.DeadLetterReason);
            Assert.Equal("Exceeded max delivery count", deadLetter.DeadLetterErrorDescription);
        }

        [Fact]
        public async Task WithEmptyBatch_DoesNotThrow()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatch([], "primary", "orders");

            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal(0, await context.DeadLetters.CountAsync());
        }
    }

    public class BackfillProviderName
    {
        [Fact]
        public async Task AssignsTheProviderToQueueRowsWithoutOneOfThatQueueOnly()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("legacy-1", providerName: null), Build("legacy-2", queueName: "payments", providerName: null), Build("tracked", providerName: "secondary"));

            var updated = await repository.BackfillProviderName("primary", "ORDERS", null);

            Assert.Equal(1, updated);
            await using var context = await factory.CreateDbContextAsync();
            var providers = await context.DeadLetters.ToDictionaryAsync(d => d.MessageId, d => d.ProviderName);
            Assert.Equal("primary", providers["legacy-1"]);
            Assert.Null(providers["legacy-2"]);
            Assert.Equal("secondary", providers["tracked"]);
        }

        [Fact]
        public async Task AssignsTheProviderToSubscriptionRowsOfThatSubscriptionOnly()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(
                factory,
                Build("a", queueName: "order-placed", subscriptionName: "notification-handler", providerName: null),
                Build("b", queueName: "order-placed", subscriptionName: "audit-handler", providerName: null),
                Build("c", queueName: "order-placed", providerName: null));

            var updated = await repository.BackfillProviderName("primary", "order-placed", "Notification-Handler");

            Assert.Equal(1, updated);
            await using var context = await factory.CreateDbContextAsync();
            var providers = await context.DeadLetters.ToDictionaryAsync(d => d.MessageId, d => d.ProviderName);
            Assert.Equal("primary", providers["a"]);
            Assert.Null(providers["b"]);
            Assert.Null(providers["c"]);
        }

        [Fact]
        public async Task WithNothingToBackfill_ReturnsZero()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("tracked"));

            Assert.Equal(0, await repository.BackfillProviderName("secondary", "orders", null));
        }
    }

    public class SaveBatchForSubscription
    {
        [Fact]
        public async Task StoresTheProviderNameForASubscription()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatchForSubscription([new FakeDeadLetterMessage { MessageId = "msg-1" }], "secondary", "order-placed", "notification-handler");

            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal("secondary", (await context.DeadLetters.SingleAsync()).ProviderName);
        }

        [Fact]
        public async Task RaisesAnEventWithTheSubscriptionName()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterEvents = new FakeDeadLetterEvents();
            var deadLetterRepository = new DeadLetterRepository(factory, deadLetterEvents);

            await deadLetterRepository.SaveBatchForSubscription([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "order-placed", "notification-handler");

            var recorded = Assert.Single(deadLetterEvents.Recorded);
            Assert.Equal("order-placed", recorded.QueueName);
            Assert.Equal("notification-handler", recorded.SubscriptionName);
        }

        [Fact]
        public async Task PersistsMessagesWithSubscriptionName()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.SaveBatchForSubscription([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "order-placed", "notification-handler");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal("order-placed", deadLetter.QueueName);
            Assert.Equal("notification-handler", deadLetter.SubscriptionName);
        }
    }

    public class GetLastIngestionTime
    {
        [Fact]
        public async Task IsPerProvider()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var enqueuedTime = TruncateToMillisecond(DateTimeOffset.UtcNow.AddHours(-1));
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1", EnqueuedTime = enqueuedTime }], "primary", "orders");

            Assert.Equal(enqueuedTime, await repository.GetLastIngestionTime("primary", "orders"));
            Assert.Null(await repository.GetLastIngestionTime("secondary", "orders"));
        }

        [Fact]
        public async Task CountsARowWithoutProviderForEveryProvider()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("legacy", providerName: null));

            Assert.NotNull(await repository.GetLastIngestionTime("primary", "orders"));
            Assert.NotNull(await repository.GetLastIngestionTime("secondary", "orders"));
        }

        [Fact]
        public async Task WithNoMessages_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var result = await repository.GetLastIngestionTime("primary", "orders");

            Assert.Null(result);
        }

        [Fact]
        public async Task ReturnsMostRecentDeadLetteredAt()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var older = DateTimeOffset.UtcNow.AddHours(-2);
            var newer = TruncateToMillisecond(DateTimeOffset.UtcNow.AddHours(-1));
            await repository.SaveBatch([
                new FakeDeadLetterMessage { MessageId = "msg-1", EnqueuedTime = older },
                new FakeDeadLetterMessage { MessageId = "msg-2", EnqueuedTime = newer }
            ], "primary", "orders");

            var result = await repository.GetLastIngestionTime("primary", "orders");

            Assert.Equal(newer, result);
        }

        [Fact]
        public async Task IgnoresMessagesFromEventSubscriptions()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatchForSubscription([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders", "some-subscriber");

            var result = await repository.GetLastIngestionTime("primary", "orders");

            Assert.Null(result);
        }

        [Fact]
        public async Task IgnoresMessagesFromOtherQueues()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "payments");

            var result = await repository.GetLastIngestionTime("primary", "orders");

            Assert.Null(result);
        }
    }

    public class GetLastIngestionTimeForSubscription
    {
        [Fact]
        public async Task WithNoMessages_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var result = await repository.GetLastIngestionTimeForSubscription("primary", "order-placed", "notification-handler");

            Assert.Null(result);
        }

        [Fact]
        public async Task ReturnsMostRecentDeadLetteredAtForMatchingSubscription()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var enqueuedTime = TruncateToMillisecond(DateTimeOffset.UtcNow.AddHours(-1));
            await repository.SaveBatchForSubscription([new FakeDeadLetterMessage { MessageId = "msg-1", EnqueuedTime = enqueuedTime }], "primary", "order-placed", "notification-handler");
            await repository.SaveBatchForSubscription([new FakeDeadLetterMessage { MessageId = "msg-2" }], "primary", "order-placed", "audit-log-handler");

            var result = await repository.GetLastIngestionTimeForSubscription("primary", "order-placed", "notification-handler");

            Assert.Equal(enqueuedTime, result);
        }
    }

    public class GetAll
    {
        [Fact]
        public async Task WithNoMessages_ReturnsEmptyCollection()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var result = await repository.GetAll();

            Assert.Empty(result);
        }

        [Fact]
        public async Task ReturnsAllMessagesOrderedByMostRecentFirst()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var older = DateTimeOffset.UtcNow.AddHours(-2);
            var newer = DateTimeOffset.UtcNow.AddHours(-1);
            await repository.SaveBatch([
                new FakeDeadLetterMessage { MessageId = "msg-old", EnqueuedTime = older },
                new FakeDeadLetterMessage { MessageId = "msg-new", EnqueuedTime = newer }
            ], "primary", "orders");

            var result = await repository.GetAll();

            Assert.Equal(["msg-new", "msg-old"], result.Select(d => d.MessageId));
        }
    }

    public class Query
    {
        [Fact]
        public async Task WithProviderName_ReturnsOnlyDeadLettersOfThatProvider()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a", providerName: "primary"), Build("b", providerName: "secondary"), Build("c", providerName: null));

            var result = await repository.Query(new DeadLetterQuery { ProviderName = "SECONDARY", IncludeTotalCount = true });

            Assert.Equal("b", Assert.Single(result.Items).MessageId);
            Assert.Equal(1, result.TotalCount);
        }

        [Fact]
        public async Task WithNoMessages_ReturnsEmptyPage()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var result = await repository.Query(new DeadLetterQuery { IncludeTotalCount = true });

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        }

        [Fact]
        public async Task WithoutIncludeTotalCount_LeavesTotalCountNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"));

            var result = await repository.Query(new DeadLetterQuery());

            Assert.Null(result.TotalCount);
        }

        [Fact]
        public async Task ReturnsNewestFirstWithMessageIdAsTieBreaker()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("b", 0), Build("c", 5), Build("a", 0), Build("d", -5));

            var result = await repository.Query(new DeadLetterQuery());

            Assert.Equal(["c", "a", "b", "d"], result.Items.Select(d => d.MessageId));
        }

        [Fact]
        public async Task FiltersByQueueName()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a", queueName: "orders"), Build("b", queueName: "invoices"));

            var result = await repository.Query(new DeadLetterQuery { QueueName = "invoices" });

            Assert.Equal("b", Assert.Single(result.Items).MessageId);
        }

        [Fact]
        public async Task FiltersBySubscriptionName()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a", queueName: "topic", subscriptionName: "billing"), Build("b", queueName: "topic", subscriptionName: "shipping"), Build("c"));

            var result = await repository.Query(new DeadLetterQuery { SubscriptionName = "shipping" });

            Assert.Equal("b", Assert.Single(result.Items).MessageId);
        }

        [Fact]
        public async Task FiltersByStatus()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"), Build("b", status: DeadLetterStatus.Requeued));

            var result = await repository.Query(new DeadLetterQuery { Status = DeadLetterStatus.Requeued });

            Assert.Equal("b", Assert.Single(result.Items).MessageId);
        }

        [Fact]
        public async Task FiltersByMessageId()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"), Build("ab"));

            var result = await repository.Query(new DeadLetterQuery { MessageId = "a" });

            Assert.Equal("a", Assert.Single(result.Items).MessageId);
        }

        [Fact]
        public async Task CombinesFilters()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(
                factory,
                Build("a", queueName: "orders"),
                Build("b", queueName: "orders", status: DeadLetterStatus.Requeued),
                Build("c", queueName: "invoices"),
                Build("d", queueName: "orders", subscriptionName: "billing"));

            var result = await repository.Query(new DeadLetterQuery { QueueName = "orders", Status = DeadLetterStatus.Pending, SubscriptionName = "billing", IncludeTotalCount = true });

            Assert.Equal("d", Assert.Single(result.Items).MessageId);
            Assert.Equal(1, result.TotalCount);
        }

        [Fact]
        public async Task WithFiltersMatchingNothing_ReturnsEmptyPageWithZeroTotal()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"));

            var result = await repository.Query(new DeadLetterQuery { QueueName = "missing", IncludeTotalCount = true });

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        }

        [Fact]
        public async Task PagesWithSkipAndTake()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a", 4), Build("b", 3), Build("c", 2), Build("d", 1));

            var result = await repository.Query(new DeadLetterQuery { Skip = 1, Take = 2 });

            Assert.Equal(["b", "c"], result.Items.Select(d => d.MessageId));
        }

        [Fact]
        public async Task WithSkipAndWithoutTake_ReturnsTheRest()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a", 2), Build("b", 1), Build("c", 0));

            var result = await repository.Query(new DeadLetterQuery { Skip = 1 });

            Assert.Equal(["b", "c"], result.Items.Select(d => d.MessageId));
        }

        [Fact]
        public async Task WithoutTake_ReturnsOnlyTheDefaultPageSizeNewestFirst()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Enumerable.Range(0, DeadLetterQuery.DefaultTake + 1).Select(i => Build($"m{i:D3}", i)).ToArray());

            var result = await repository.Query(new DeadLetterQuery { IncludeTotalCount = true });

            Assert.Equal(DeadLetterQuery.DefaultTake, result.Items.Count);
            Assert.Equal($"m{DeadLetterQuery.DefaultTake:D3}", result.Items.First().MessageId);
            Assert.Equal(DeadLetterQuery.DefaultTake + 1, result.TotalCount);
        }

        [Fact]
        public async Task WithTakeAboveTheDefault_HonorsTheExplicitTake()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Enumerable.Range(0, DeadLetterQuery.DefaultTake + 5).Select(i => Build($"m{i:D3}", i)).ToArray());

            var result = await repository.Query(new DeadLetterQuery { Take = DeadLetterQuery.DefaultTake + 5 });

            Assert.Equal(DeadLetterQuery.DefaultTake + 5, result.Items.Count);
        }

        [Fact]
        public async Task WithSkipBeyondTheEnd_ReturnsEmptyPageButFullTotal()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"), Build("b"));

            var result = await repository.Query(new DeadLetterQuery { Skip = 10, Take = 5, IncludeTotalCount = true });

            Assert.Empty(result.Items);
            Assert.Equal(2, result.TotalCount);
        }

        [Fact]
        public async Task WithTakeOne_ReturnsTheNewest()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a", 1), Build("b", 2));

            var result = await repository.Query(new DeadLetterQuery { Take = 1 });

            Assert.Equal("b", Assert.Single(result.Items).MessageId);
        }

        [Fact]
        public async Task WithTakeZeroAndTotalCount_ReturnsOnlyTheCount()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"), Build("b"));

            var result = await repository.Query(new DeadLetterQuery { Take = 0, IncludeTotalCount = true });

            Assert.Empty(result.Items);
            Assert.Equal(2, result.TotalCount);
        }

        [Fact]
        public async Task WithTakeLargerThanTheData_ReturnsEverything()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("a"), Build("b"));

            var result = await repository.Query(new DeadLetterQuery { Take = 1000 });

            Assert.Equal(2, result.Items.Count);
        }

        [Fact]
        public async Task TotalCountIgnoresSkipAndTake()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, BuildMany(30));

            var result = await repository.Query(new DeadLetterQuery { Skip = 5, Take = 10, IncludeTotalCount = true });

            Assert.Equal(10, result.Items.Count);
            Assert.Equal(30, result.TotalCount);
        }

        [Fact]
        public async Task MapsEveryColumn()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var requeuedAt = Baseline.AddHours(1);
            await Seed(
                factory,
                new DeadLetter
                {
                    MessageId = "m1",
                    QueueName = "topic",
                    SubscriptionName = "billing",
                    MessageBody = "body",
                    MessageProperties = "{\"k\":1}",
                    DeadLetteredAt = Baseline,
                    DeadLetterReason = "reason",
                    DeadLetterErrorDescription = "description",
                    Status = DeadLetterStatus.Requeued,
                    RequeuedAt = requeuedAt,
                    RequeuedBy = "ops"
                });

            var deadLetter = Assert.Single((await repository.Query(new DeadLetterQuery())).Items);

            Assert.Equal("m1", deadLetter.MessageId);
            Assert.Equal("topic", deadLetter.QueueName);
            Assert.Equal("billing", deadLetter.SubscriptionName);
            Assert.Equal("body", deadLetter.MessageBody);
            Assert.Equal("{\"k\":1}", deadLetter.MessageProperties);
            Assert.Equal(Baseline, deadLetter.DeadLetteredAt);
            Assert.Equal("reason", deadLetter.DeadLetterReason);
            Assert.Equal("description", deadLetter.DeadLetterErrorDescription);
            Assert.Equal(DeadLetterStatus.Requeued, deadLetter.Status);
            Assert.Equal(requeuedAt, deadLetter.RequeuedAt);
            Assert.Equal("ops", deadLetter.RequeuedBy);
        }

        [Fact]
        public async Task FiltersOrdersAndPagesInTheDatabase()
        {
            var recordingCommandInterceptor = new RecordingCommandInterceptor();
            using var factory = new SqliteDbContextFactory(recordingCommandInterceptor);
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, BuildMany(300));

            var result = await repository.Query(new DeadLetterQuery { QueueName = "orders", Status = DeadLetterStatus.Pending, Skip = 20, Take = 5 });

            var commandText = Assert.Single(recordingCommandInterceptor.SelectCommandTexts);
            Assert.Equal(5, result.Items.Count);
            Assert.Contains("WHERE", commandText);
            Assert.Contains("ORDER BY", commandText);
            Assert.Contains("LIMIT", commandText);
            Assert.Contains("OFFSET", commandText);
        }

        [Fact]
        public async Task WithoutIncludeTotalCount_RunsASingleStatement()
        {
            var recordingCommandInterceptor = new RecordingCommandInterceptor();
            using var factory = new SqliteDbContextFactory(recordingCommandInterceptor);
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, BuildMany(10));

            await repository.Query(new DeadLetterQuery { Take = 3 });

            Assert.Single(recordingCommandInterceptor.SelectCommandTexts);
        }

        [Fact]
        public async Task WithIncludeTotalCount_CountsInTheDatabase()
        {
            var recordingCommandInterceptor = new RecordingCommandInterceptor();
            using var factory = new SqliteDbContextFactory(recordingCommandInterceptor);
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, BuildMany(300));

            await repository.Query(new DeadLetterQuery { Take = 5, IncludeTotalCount = true });

            Assert.Equal(2, recordingCommandInterceptor.SelectCommandTexts.Count);
            Assert.Single(recordingCommandInterceptor.SelectCommandTexts, commandText => commandText.Contains("COUNT(*)"));
        }
    }

    public class Get
    {
        [Fact]
        public async Task WithExistingMessageId_ReturnsDeadLetter()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            var result = await repository.Get("msg-1");

            Assert.NotNull(result);
            Assert.Equal("msg-1", result.MessageId);
        }

        [Fact]
        public async Task WithUnknownMessageId_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var result = await repository.Get("nonexistent-id");

            Assert.Null(result);
        }
    }

    public class MarkAsRequeued
    {
        [Fact]
        public async Task UpdatesStatusAndRequeuedFields()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await repository.MarkAsRequeued("msg-1", "admin");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal(DeadLetterStatus.Requeued, deadLetter.Status);
            Assert.Equal("admin", deadLetter.RequeuedBy);
            Assert.NotNull(deadLetter.RequeuedAt);
        }

        [Fact]
        public async Task WithNullRequeuedBy_StoresNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await repository.MarkAsRequeued("msg-1", null);

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Null(deadLetter.RequeuedBy);
        }

        [Fact]
        public async Task WithReplacementMessageBody_StoresItAndKeepsTheOriginalBody()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1", RawBody = "original" }], "primary", "orders");

            await repository.MarkAsRequeued("msg-1", "admin", "corrected");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal("original", deadLetter.MessageBody);
            Assert.Equal("corrected", deadLetter.ReplacementMessageBody);
        }

        [Fact]
        public async Task WithoutReplacementMessageBody_LeavesItNull()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await repository.MarkAsRequeued("msg-1", "admin");

            await using var context = await factory.CreateDbContextAsync();
            Assert.Null((await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1")).ReplacementMessageBody);
        }

        [Fact]
        public async Task WithPendingMessage_ReturnsTrue()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            Assert.True(await repository.MarkAsRequeued("msg-1", "admin"));
        }

        [Fact]
        public async Task WithAlreadyRequeuedMessage_ReturnsFalseAndKeepsTheFirstRequeue()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");
            await repository.MarkAsRequeued("msg-1", "first", "first-body");

            var claimed = await repository.MarkAsRequeued("msg-1", "second", "second-body");

            Assert.False(claimed);
            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal("first", deadLetter.RequeuedBy);
            Assert.Equal("first-body", deadLetter.ReplacementMessageBody);
        }

        [Fact]
        public async Task WithUnknownMessageId_ReturnsFalse()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            Assert.False(await repository.MarkAsRequeued("nonexistent-id", "admin"));
        }
    }

    public class RevertRequeued
    {
        [Fact]
        public async Task RestoresPendingStatusAndClearsRequeuedFields()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1", RawBody = "original" }], "primary", "orders");
            await repository.MarkAsRequeued("msg-1", "admin", "corrected");

            await repository.RevertRequeued("msg-1");

            await using var context = await factory.CreateDbContextAsync();
            var deadLetter = await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1");
            Assert.Equal(DeadLetterStatus.Pending, deadLetter.Status);
            Assert.Null(deadLetter.RequeuedAt);
            Assert.Null(deadLetter.RequeuedBy);
            Assert.Null(deadLetter.ReplacementMessageBody);
            Assert.Equal("original", deadLetter.MessageBody);
        }

        [Fact]
        public async Task WithPendingMessage_LeavesItPending()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            await repository.RevertRequeued("msg-1");

            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal(DeadLetterStatus.Pending, (await context.DeadLetters.SingleAsync(d => d.MessageId == "msg-1")).Status);
        }

        [Fact]
        public async Task WithUnknownMessageId_DoesNotThrow()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            await repository.RevertRequeued("nonexistent-id");
        }
    }

    public class DeletePending
    {
        [Fact]
        public async Task RemovesTheMessage()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");

            Assert.True(await repository.DeletePending("msg-1"));

            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.DeadLetters.AnyAsync(d => d.MessageId == "msg-1"));
        }

        [Fact]
        public async Task WithUnknownMessageId_ReturnsFalse()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            Assert.False(await repository.DeletePending("nonexistent-id"));
        }

        [Fact]
        public async Task WithRequeuedMessage_ReturnsFalseAndKeepsTheRecord()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "msg-1" }], "primary", "orders");
            await repository.MarkAsRequeued("msg-1", "admin");

            Assert.False(await repository.DeletePending("msg-1"));

            await using var context = await factory.CreateDbContextAsync();
            Assert.True(await context.DeadLetters.AnyAsync(d => d.MessageId == "msg-1"));
        }
    }

    public class DeleteRequeuedOlderThan
    {
        [Fact]
        public async Task DeletesOnlyRequeuedMessagesOlderThanAge()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "old-requeued" }, new FakeDeadLetterMessage { MessageId = "new-requeued" }, new FakeDeadLetterMessage { MessageId = "still-pending" }], "primary", "orders");
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.DeadLetters
                    .Where(d => d.MessageId == "old-requeued")
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeadLetterStatus.Requeued).SetProperty(d => d.RequeuedAt, DateTimeOffset.UtcNow.AddDays(-10)));
                await context.DeadLetters
                    .Where(d => d.MessageId == "new-requeued")
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeadLetterStatus.Requeued).SetProperty(d => d.RequeuedAt, DateTimeOffset.UtcNow));
            }

            var deletedCount = await repository.DeleteRequeuedOlderThan(TimeSpan.FromDays(7));

            Assert.Equal(1, deletedCount);
            await using var verifyContext = await factory.CreateDbContextAsync();
            Assert.False(await verifyContext.DeadLetters.AnyAsync(d => d.MessageId == "old-requeued"));
            Assert.True(await verifyContext.DeadLetters.AnyAsync(d => d.MessageId == "new-requeued"));
            Assert.True(await verifyContext.DeadLetters.AnyAsync(d => d.MessageId == "still-pending"));
        }

        [Fact]
        public async Task WithNothingToDelete_ReturnsZero()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var deletedCount = await repository.DeleteRequeuedOlderThan(TimeSpan.FromDays(7));

            Assert.Equal(0, deletedCount);
        }
    }

    public class DeletePendingOlderThan
    {
        [Fact]
        public async Task DeletesOnlyPendingMessagesOlderThanAge_AndReturnsThem()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([
                new FakeDeadLetterMessage { MessageId = "old-1", EnqueuedTime = DateTimeOffset.UtcNow.AddDays(-40) },
                new FakeDeadLetterMessage { MessageId = "new-1", EnqueuedTime = DateTimeOffset.UtcNow }
            ], "primary", "orders");

            var purged = await repository.DeletePendingOlderThan(TimeSpan.FromDays(30), 500);

            Assert.Single(purged);
            Assert.Equal("old-1", purged.Single().MessageId);
            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.DeadLetters.AnyAsync(d => d.MessageId == "old-1"));
            Assert.True(await context.DeadLetters.AnyAsync(d => d.MessageId == "new-1"));
        }

        [Fact]
        public async Task DoesNotDeleteRequeuedMessages()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await repository.SaveBatch([new FakeDeadLetterMessage { MessageId = "old-requeued", EnqueuedTime = DateTimeOffset.UtcNow.AddDays(-40) }], "primary", "orders");
            await using (var context = await factory.CreateDbContextAsync())
                await context.DeadLetters
                    .Where(d => d.MessageId == "old-requeued")
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DeadLetterStatus.Requeued));

            var purged = await repository.DeletePendingOlderThan(TimeSpan.FromDays(30), 500);

            Assert.Empty(purged);
        }

        [Fact]
        public async Task WithNothingToDelete_ReturnsEmptyCollection()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var purged = await repository.DeletePendingOlderThan(TimeSpan.FromDays(30), 500);

            Assert.Empty(purged);
        }

        [Fact]
        public async Task WithMoreCandidatesThanBatchSize_DeletesOnlyOneBatchPerCall()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var messages = Enumerable.Range(0, 5)
                .Select(i => new FakeDeadLetterMessage { MessageId = $"old-{i}", EnqueuedTime = DateTimeOffset.UtcNow.AddDays(-40) })
                .ToArray();
            await repository.SaveBatch(messages, "primary", "orders");

            var purged = await repository.DeletePendingOlderThan(TimeSpan.FromDays(30), 2);

            Assert.Equal(2, purged.Count);
            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal(3, await context.DeadLetters.CountAsync());
        }

        [Fact]
        public async Task CalledRepeatedly_DeletesAllCandidatesAcrossBatches()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var messages = Enumerable.Range(0, 501)
                .Select(i => new FakeDeadLetterMessage { MessageId = $"old-{i}", EnqueuedTime = DateTimeOffset.UtcNow.AddDays(-40) })
                .ToArray();
            await repository.SaveBatch(messages, "primary", "orders");

            var purgedIds = new List<string>();
            IReadOnlyCollection<PurgedDeadLetter> purged;
            while ((purged = await repository.DeletePendingOlderThan(TimeSpan.FromDays(30), 500)).Count > 0)
                purgedIds.AddRange(purged.Select(d => d.MessageId));

            Assert.Equal(501, purgedIds.Distinct().Count());
            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal(0, await context.DeadLetters.CountAsync());
        }

        [Fact]
        public async Task PurgedRecordsCarryQueueNameAndMessageProperties()
        {
            using var factory = new SqliteDbContextFactory();
            var repository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            var message = new FakeDeadLetterMessage
            {
                MessageId = "old-1",
                EnqueuedTime = DateTimeOffset.UtcNow.AddDays(-40),
                ApplicationProperties = new Dictionary<string, object> { ["source"] = "orders-api" }
            };
            await repository.SaveBatch([message], "primary", "orders");

            var purged = await repository.DeletePendingOlderThan(TimeSpan.FromDays(30), 500);

            var purgedDeadLetter = purged.Single();
            Assert.Equal("orders", purgedDeadLetter.QueueName);
            Assert.Contains("orders-api", purgedDeadLetter.MessageProperties);
        }
    }

    public class DeleteResolvedRequeued
    {
        [Fact]
        public async Task DeletesExistingRecordAndReturnsMetadata()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterRepository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, new DeadLetter
            {
                MessageId = "msg-1",
                ProviderName = "primary",
                QueueName = "orders",
                SubscriptionName = "billing",
                MessageBody = "{}",
                MessageProperties = "{}",
                DeadLetteredAt = Baseline,
                Status = DeadLetterStatus.Requeued,
                RequeuedAt = Baseline.AddMinutes(5),
                RequeuedBy = "ops@example.com"
            });

            var resolved = await deadLetterRepository.DeleteResolvedRequeued("msg-1");

            Assert.NotNull(resolved);
            Assert.Equal("msg-1", resolved.MessageId);
            Assert.Equal("primary", resolved.ProviderName);
            Assert.Equal("orders", resolved.QueueName);
            Assert.Equal("billing", resolved.SubscriptionName);
            Assert.Equal("ops@example.com", resolved.RequeuedBy);
            await using var context = await factory.CreateDbContextAsync();
            Assert.False(await context.DeadLetters.AnyAsync(d => d.MessageId == "msg-1"));
        }

        [Fact]
        public async Task WhenRecordDoesNotExist_ReturnsNull()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterRepository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());

            var resolved = await deadLetterRepository.DeleteResolvedRequeued("missing");

            Assert.Null(resolved);
        }

        [Fact]
        public async Task CalledTwice_ReturnsMetadataOnlyOnce()
        {
            using var factory = new SqliteDbContextFactory();
            var deadLetterRepository = new DeadLetterRepository(factory, new FakeDeadLetterEvents());
            await Seed(factory, Build("msg-1", status: DeadLetterStatus.Requeued));

            var first = await deadLetterRepository.DeleteResolvedRequeued("msg-1");
            var second = await deadLetterRepository.DeleteResolvedRequeued("msg-1");

            Assert.NotNull(first);
            Assert.Null(second);
        }
    }
}

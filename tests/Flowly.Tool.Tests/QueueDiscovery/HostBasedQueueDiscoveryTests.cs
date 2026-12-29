using System.Text.Json;
using Flowly.Tool.QueueDiscovery;

namespace Flowly.Tool.Tests.QueueDiscovery;

public class HostBasedQueueDiscoveryTests
{
    public class ParseOutput
    {
        [Fact]
        public void WithPublisherOnlyEventEntry_ReturnsEventWithNullSubscriptionName()
        {
            var tempFile = Path.GetTempFileName();

            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    Queues = Array.Empty<object>(),
                    Events = new[]
                    {
                        new
                        {
                            TopicName = "order-placed",
                            SubscriptionName = (string?)null,
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null
                        }
                    }
                });

                File.WriteAllText(tempFile, json);

                var (_, events) = HostBasedQueueDiscovery.ParseOutput(tempFile, null);

                var discoveredEvent = Assert.Single(events);
                Assert.Equal("order-placed", discoveredEvent.TopicName);
                Assert.Null(discoveredEvent.SubscriptionName);
                Assert.Equal("azure-service-bus", discoveredEvent.ProviderName);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Fact]
        public void WithDuplicatePublisherOnlyAndSubscriberEntries_DeduplicatesAndOrdersSafely()
        {
            var tempFile = Path.GetTempFileName();

            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    Queues = Array.Empty<object>(),
                    Events = new[]
                    {
                        new
                        {
                            TopicName = "order-placed",
                            SubscriptionName = (string?)"notify-handler",
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)true
                        },
                        new
                        {
                            TopicName = "order-placed",
                            SubscriptionName = (string?)null,
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null
                        },
                        new
                        {
                            TopicName = "ORDER-PLACED",
                            SubscriptionName = (string?)null,
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null
                        }
                    }
                });

                File.WriteAllText(tempFile, json);

                var (_, events) = HostBasedQueueDiscovery.ParseOutput(tempFile, null);

                Assert.Equal(2, events.Count);
                Assert.Null(events[0].SubscriptionName);
                Assert.Equal("notify-handler", events[1].SubscriptionName);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Fact]
        public void WithReplyQueueEntry_PreservesIsReplyQueueTrue()
        {
            var tempFile = Path.GetTempFileName();

            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    Queues = new[]
                    {
                        new
                        {
                            QueueName = "my-reply-sender",
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            RequiresSession = false,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null,
                            LockDuration = (string?)null,
                            IsReplyQueue = true
                        }
                    },
                    Events = Array.Empty<object>()
                });

                File.WriteAllText(tempFile, json);

                var (queues, _) = HostBasedQueueDiscovery.ParseOutput(tempFile, null);

                var queue = Assert.Single(queues);
                Assert.Equal("my-reply-sender", queue.Name);
                Assert.True(queue.IsReplyQueue);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Fact]
        public void WithoutIsReplyQueueProperty_DefaultsIsReplyQueueToFalse()
        {
            var tempFile = Path.GetTempFileName();

            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    Queues = new[]
                    {
                        new
                        {
                            QueueName = "orders",
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            RequiresSession = false,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null,
                            LockDuration = (string?)null
                        }
                    },
                    Events = Array.Empty<object>()
                });

                File.WriteAllText(tempFile, json);

                var (queues, _) = HostBasedQueueDiscovery.ParseOutput(tempFile, null);

                var queue = Assert.Single(queues);
                Assert.False(queue.IsReplyQueue);
            }
            finally
            {
                File.Delete(tempFile);
            }
        }

        [Fact]
        public void WithConflictingIsReplyQueueEntries_ThrowsInvalidOperationException()
        {
            var tempFile = Path.GetTempFileName();

            try
            {
                var json = JsonSerializer.Serialize(new
                {
                    Queues = new[]
                    {
                        new
                        {
                            QueueName = "shared-name",
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            RequiresSession = false,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null,
                            LockDuration = (string?)null,
                            IsReplyQueue = true
                        },
                        new
                        {
                            QueueName = "shared-name",
                            ProviderName = "azure-service-bus",
                            IsPrimary = true,
                            RequiresSession = false,
                            DefaultMessageTimeToLive = (string?)null,
                            DeadLetterOnMessageExpiration = (bool?)null,
                            LockDuration = (string?)null,
                            IsReplyQueue = false
                        }
                    },
                    Events = Array.Empty<object>()
                });

                File.WriteAllText(tempFile, json);

                Assert.Throws<InvalidOperationException>(() => HostBasedQueueDiscovery.ParseOutput(tempFile, null));
            }
            finally
            {
                File.Delete(tempFile);
            }
        }
    }
}

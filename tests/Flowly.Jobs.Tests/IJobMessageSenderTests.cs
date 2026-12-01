using Flowly.Jobs.Model;

namespace Flowly.Jobs.Tests;

public class IJobMessageSenderTests
{
    public class QueueJob
    {
        [Fact]
        public async Task WithOnlyCustomProperties_DefaultImplementationForwardsToTheOtherOverload()
        {
            var minimalJobMessageSender = new MinimalJobMessageSender();
            var customProperties = new Dictionary<string, string> { ["tenant"] = "contoso" };
            using var cancellationTokenSource = new CancellationTokenSource();

            await ((IJobMessageSender)minimalJobMessageSender).QueueJob(new SomeJobMessage(), new JobSubmitOptions { CustomProperties = customProperties }, cancellationTokenSource.Token);

            Assert.Same(customProperties, minimalJobMessageSender.ReceivedCustomProperties);
            Assert.Equal(cancellationTokenSource.Token, minimalJobMessageSender.ReceivedToken);
        }

        [Fact]
        public async Task WithCorrelationId_DefaultImplementationThrowsNotSupportedException()
        {
            IJobMessageSender jobMessageSender = new MinimalJobMessageSender();

            await Assert.ThrowsAsync<NotSupportedException>(() => jobMessageSender.QueueJob(new SomeJobMessage(), new JobSubmitOptions { CorrelationId = "batch-1" }));
        }

        [Fact]
        public async Task WithSubmittedBy_DefaultImplementationThrowsNotSupportedException()
        {
            IJobMessageSender jobMessageSender = new MinimalJobMessageSender();

            await Assert.ThrowsAsync<NotSupportedException>(() => jobMessageSender.QueueJob(new SomeJobMessage(), new JobSubmitOptions { SubmittedBy = "user-1" }));
        }
    }

    private class MinimalJobMessageSender : IJobMessageSender
    {
        public IReadOnlyDictionary<string, string>? ReceivedCustomProperties { get; private set; }

        public CancellationToken ReceivedToken { get; private set; }

        public Task<JobId> QueueJob<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
            where TMessage : IJobMessage
        {
            ReceivedCustomProperties = customProperties;
            ReceivedToken = cancellationToken;
            return Task.FromResult(new JobId(Guid.NewGuid()));
        }

        public Task StartRecurringJob(Guid jobId) => Task.CompletedTask;
    }

    private record SomeJobMessage : IJobMessage
    {
        public string Description => "some description";
        public string JobTypeName => "SomeJob";
    }
}

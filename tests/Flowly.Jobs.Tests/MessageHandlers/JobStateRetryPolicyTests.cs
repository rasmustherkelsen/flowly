using Flowly.Jobs.MessageHandlers;
using Flowly.Jobs.Messages;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Receivers;

namespace Flowly.Jobs.Tests.MessageHandlers;

public class JobStateRetryPolicyTests
{
    public class Constants
    {
        [Fact]
        public void RetryForLongerThanAMinute()
        {
            Assert.True(JobStateRetryPolicy.MaxRetries * JobStateRetryPolicy.DelaySeconds > 60);
        }

        [Fact]
        public void DelayRetriesByAtLeastOneSecond()
        {
            Assert.True(JobStateRetryPolicy.DelaySeconds >= 1);
        }
    }

    public class HandlerOptions
    {
        [Fact]
        public void CreateJobStateHandler_RetriesWithDelay()
            => AssertRetriesWithDelay<CreateJobStateHandler, FlowlysysCreateJobStateMessage>();

        [Fact]
        public void UpdateJobStateHandler_RetriesWithDelay()
            => AssertRetriesWithDelay<UpdateJobStateHandler, FlowlysysUpdateJobStateMessage>();

        [Fact]
        public void JobFailedHandler_RetriesWithDelay()
            => AssertRetriesWithDelay<JobFailedHandler, FlowlysysJobFailedMessage>();

        [Fact]
        public void CreateRecurringJobStateHandler_RetriesWithDelay()
            => AssertRetriesWithDelay<CreateRecurringJobStateHandler, FlowlysysCreateRecurringJobStateMessage>();

        [Fact]
        public void UpdateCustomJobStateHandler_RetriesWithDelay()
            => AssertRetriesWithDelay<UpdateCustomJobStateHandler, FlowlysysUpdateJobCustomStateMessage>();

        [Fact]
        public void JobIsAliveMessageHandler_RetriesWithDelay()
            => AssertRetriesWithDelay<JobIsAliveMessageHandler, FlowlysysJobIsAliveMessage>();

        [Fact]
        public void JobIsAliveMessageHandler_KeepsConcurrencyFromConfigure()
            => Assert.Equal(Environment.ProcessorCount, MessageHandlerOptionsResolver.Resolve<JobIsAliveMessageHandler, FlowlysysJobIsAliveMessage>(new KebabCaseTopologyNameResolver()).MaxConcurrentCalls);

        private static void AssertRetriesWithDelay<THandler, TMessage>() where THandler : class
        {
            var options = MessageHandlerOptionsResolver.Resolve<THandler, TMessage>(new KebabCaseTopologyNameResolver());

            Assert.Equal(JobStateRetryPolicy.MaxRetries, options.MaxRetries);
            Assert.Equal(JobStateRetryPolicy.DelaySeconds, options.RetryDelaySeconds);
        }
    }
}

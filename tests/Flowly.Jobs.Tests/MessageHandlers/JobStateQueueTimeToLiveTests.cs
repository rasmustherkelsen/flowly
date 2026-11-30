using Flowly.Jobs.MessageHandlers;
using Flowly.Jobs.Messages;
using Flowly.MessageInfrastructure;
using Flowly.MessageInfrastructure.Receivers;

namespace Flowly.Jobs.Tests.MessageHandlers;

public class JobStateQueueTimeToLiveTests
{
    public class Constants
    {
        [Fact]
        public void KeepsMessagesForFourteenDays()
            => Assert.Equal(TimeSpan.FromDays(14), TimeSpan.Parse(JobStateQueueTimeToLive.TimeToLive));
    }

    public class HandlerOptions
    {
        [Fact]
        public void CreateJobStateHandler_KeepsMessagesForFourteenDays()
            => AssertKeepsMessagesForFourteenDays<CreateJobStateHandler, FlowlysysCreateJobStateMessage>();

        [Fact]
        public void UpdateJobStateHandler_KeepsMessagesForFourteenDays()
            => AssertKeepsMessagesForFourteenDays<UpdateJobStateHandler, FlowlysysUpdateJobStateMessage>();

        [Fact]
        public void JobFailedHandler_KeepsMessagesForFourteenDays()
            => AssertKeepsMessagesForFourteenDays<JobFailedHandler, FlowlysysJobFailedMessage>();

        [Fact]
        public void CreateRecurringJobStateHandler_KeepsMessagesForFourteenDays()
            => AssertKeepsMessagesForFourteenDays<CreateRecurringJobStateHandler, FlowlysysCreateRecurringJobStateMessage>();

        [Fact]
        public void UpdateCustomJobStateHandler_KeepsMessagesForFourteenDays()
            => AssertKeepsMessagesForFourteenDays<UpdateCustomJobStateHandler, FlowlysysUpdateJobCustomStateMessage>();

        [Fact]
        public void JobIsAliveMessageHandler_KeepsTheDefaultTimeToLive()
            => Assert.Equal(TimeSpan.FromDays(1), Resolve<JobIsAliveMessageHandler, FlowlysysJobIsAliveMessage>().DefaultMessageTimeToLive);

        [Fact]
        public void StartRecurringJobMessageHandler_KeepsTheDefaultTimeToLive()
            => Assert.Equal(TimeSpan.FromDays(1), Resolve<StartRecurringJobMessageHandler, FlowlysysStartRecurringJobMessage>().DefaultMessageTimeToLive);

        private static void AssertKeepsMessagesForFourteenDays<THandler, TMessage>() where THandler : class
            => Assert.Equal(TimeSpan.FromDays(14), Resolve<THandler, TMessage>().DefaultMessageTimeToLive);

        private static ResolvedMessageHandlerOptions Resolve<THandler, TMessage>() where THandler : class
            => MessageHandlerOptionsResolver.Resolve<THandler, TMessage>(new KebabCaseTopologyNameResolver());
    }
}

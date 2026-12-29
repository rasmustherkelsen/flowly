using Flowly.DeadLetters.MessageHandlers;
using Flowly.DeadLetters.Repositories;
using Flowly.DeadLetters.Tests.Fakes;
using Flowly.MessageInfrastructure.DeadLetters;
using Flowly.MessageInfrastructure.Model;

namespace Flowly.DeadLetters.Tests.MessageHandlers;

public class DeadLetterRequeueSucceededHandlerTests
{
    public class Handle
    {
        [Fact]
        public async Task WhenDeadLetterIsRemoved_EmitsRequeueSucceededEvent()
        {
            var deadLetterRepository = new FakeDeadLetterRepository
            {
                DeleteResolvedRequeuedResult = new ResolvedDeadLetter("dl-1", "primary", "orders", null, "ops@example.com")
            };
            var deadLetterEvents = new FakeDeadLetterEvents();
            var handler = new DeadLetterRequeueSucceededHandler(deadLetterRepository, deadLetterEvents);
            var context = new MessageContext<FlowlysysDeadLetterRequeueSucceededMessage>(
                new FlowlysysDeadLetterRequeueSucceededMessage("dl-1"),
                CancellationToken.None,
                MessageProperties.Empty);

            await handler.Handle(context);

            Assert.Equal(["dl-1"], deadLetterRepository.DeletedResolvedRequeuedMessageIds);
            var succeeded = Assert.Single(deadLetterEvents.RequeueSucceeded);
            Assert.Equal("dl-1", succeeded.MessageId);
            Assert.Equal("primary", succeeded.ProviderName);
            Assert.Equal("orders", succeeded.QueueName);
            Assert.Null(succeeded.SubscriptionName);
            Assert.Equal("ops@example.com", succeeded.RequeuedBy);
        }

        [Fact]
        public async Task WhenDeadLetterWasAlreadyRemoved_DoesNotEmitEvent()
        {
            var deadLetterRepository = new FakeDeadLetterRepository { DeleteResolvedRequeuedResult = null };
            var deadLetterEvents = new FakeDeadLetterEvents();
            var handler = new DeadLetterRequeueSucceededHandler(deadLetterRepository, deadLetterEvents);
            var context = new MessageContext<FlowlysysDeadLetterRequeueSucceededMessage>(
                new FlowlysysDeadLetterRequeueSucceededMessage("dl-missing"),
                CancellationToken.None,
                MessageProperties.Empty);

            await handler.Handle(context);

            Assert.Equal(["dl-missing"], deadLetterRepository.DeletedResolvedRequeuedMessageIds);
            Assert.Empty(deadLetterEvents.RequeueSucceeded);
        }
    }
}

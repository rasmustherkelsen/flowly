namespace Flowly.RabbitMQ.Tests;

public class RabbitMqStreamResumeOffsetTests
{
    public class ConsumeArguments
    {
        [Fact]
        public void WithNothingHandedOver_ReturnsTheStartOffset()
        {
            var resumeOffset = new RabbitMqStreamResumeOffset("next");

            Assert.Equal("next", resumeOffset.ConsumeArguments()["x-stream-offset"]);
        }

        [Fact]
        public void AfterDeliveriesWereHandedOver_ReturnsTheOffsetAfterTheHighest()
        {
            var resumeOffset = new RabbitMqStreamResumeOffset("first");
            resumeOffset.HandedOver(7);
            resumeOffset.HandedOver(5);

            Assert.Equal(8L, resumeOffset.ConsumeArguments()["x-stream-offset"]);
        }

        [Fact]
        public void WhenAnOffsetBelowTheHighestWasNotHandedOver_ReturnsThatOffset()
        {
            var resumeOffset = new RabbitMqStreamResumeOffset("first");
            resumeOffset.HandedOver(5);
            resumeOffset.NotHandedOver(6);
            resumeOffset.HandedOver(7);

            Assert.Equal(6L, resumeOffset.ConsumeArguments()["x-stream-offset"]);
        }

        [Fact]
        public void WhenOnlyANotHandedOverOffsetIsKnown_ReturnsThatOffset()
        {
            var resumeOffset = new RabbitMqStreamResumeOffset("first");
            resumeOffset.NotHandedOver(3);

            Assert.Equal(3L, resumeOffset.ConsumeArguments()["x-stream-offset"]);
        }

        [Fact]
        public void WhenCalledAgainWithoutNewDeliveries_ReturnsTheSameOffset()
        {
            var resumeOffset = new RabbitMqStreamResumeOffset("first");
            resumeOffset.HandedOver(5);
            resumeOffset.NotHandedOver(6);
            resumeOffset.HandedOver(7);
            resumeOffset.ConsumeArguments();

            Assert.Equal(6L, resumeOffset.ConsumeArguments()["x-stream-offset"]);
        }

        [Fact]
        public void AfterAResume_AFailedRedeliveryIsResumedAgain()
        {
            var resumeOffset = new RabbitMqStreamResumeOffset("first");
            resumeOffset.NotHandedOver(6);
            resumeOffset.ConsumeArguments();
            resumeOffset.NotHandedOver(6);

            Assert.Equal(6L, resumeOffset.ConsumeArguments()["x-stream-offset"]);
        }
    }
}

namespace Flowly.RabbitMQ.Tests;

public class RabbitMqExecutionLaneQueueNameTests
{
    public class Build
    {
        [Fact]
        public void CombinesQueueNameAndLaneWithLaneSeparator()
        {
            Assert.Equal("recurring-jobs.lane.session-a", RabbitMqExecutionLaneQueueName.Build("recurring-jobs", "session-a"));
        }
    }
}

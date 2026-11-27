using System.Text.Json;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;

namespace Flowly.Jobs.Tests.Messages;

public class FlowlysysJobFailedMessageTests
{
    public class Constructor
    {
        [Fact]
        public void StoresAllValues()
        {
            var jobId = new JobId();
            var timeStamp = new DateTime(2026, 4, 19);

            var jobFailed = new FlowlysysJobFailedMessage(jobId, "handler threw", timeStamp);

            Assert.Equal(jobId, jobFailed.JobId);
            Assert.Equal("handler threw", jobFailed.FaultReason);
            Assert.Equal(timeStamp, jobFailed.TimeStamp);
            Assert.Null(jobFailed.EndedAttempt);
        }

        [Fact]
        public void WithEndedAttempt_StoresValue()
        {
            var jobFailed = new FlowlysysJobFailedMessage(new JobId(), "handler threw", DateTime.UtcNow, 2);

            Assert.Equal(2, jobFailed.EndedAttempt);
        }
    }

    public class Deserialize
    {
        [Fact]
        public void WithoutEndedAttempt_LeavesEndedAttemptUnset()
        {
            var json = $$"""{"JobId":{"InnerId":"{{Guid.NewGuid()}}"},"FaultReason":"handler threw","TimeStamp":"2026-04-19T12:00:00Z"}""";

            var jobFailed = JsonSerializer.Deserialize<FlowlysysJobFailedMessage>(json)!;

            Assert.Equal("handler threw", jobFailed.FaultReason);
            Assert.Null(jobFailed.EndedAttempt);
        }
    }

    public class Equality
    {
        [Fact]
        public void DifferentFaultReason_NotEqual()
        {
            var jobId = new JobId();
            var timeStamp = new DateTime(2026, 4, 19);

            var first = new FlowlysysJobFailedMessage(jobId, "reason a", timeStamp);
            var second = new FlowlysysJobFailedMessage(jobId, "reason b", timeStamp);

            Assert.NotEqual(first, second);
        }
    }
}

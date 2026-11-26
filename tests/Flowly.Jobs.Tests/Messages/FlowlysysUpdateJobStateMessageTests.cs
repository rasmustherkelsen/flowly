using System.Text.Json;
using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;

namespace Flowly.Jobs.Tests.Messages;

public class FlowlysysUpdateJobStateMessageTests
{
    public class Constructor
    {
        [Fact]
        public void WithRequiredArguments_RetryAttemptDefaultsToZero()
        {
            var jobId = new JobId();
            var timeStamp = new DateTime(2026, 4, 19, 12, 0, 0, DateTimeKind.Utc);

            var updateJobState = new FlowlysysUpdateJobStateMessage(jobId, JobState.Started, timeStamp);

            Assert.Equal(jobId, updateJobState.JobId);
            Assert.Equal(JobState.Started, updateJobState.JobState);
            Assert.Equal(timeStamp, updateJobState.TimeStamp);
            Assert.Equal(0, updateJobState.RetryAttempt);
            Assert.Null(updateJobState.EndedAttempt);
        }

        [Fact]
        public void WithEndedAttempt_StoresValue()
        {
            var updateJobState = new FlowlysysUpdateJobStateMessage(new JobId(), JobState.Completed, DateTime.UtcNow, EndedAttempt: 2);

            Assert.Equal(2, updateJobState.EndedAttempt);
        }

        [Fact]
        public void WithRetryAttempt_StoresValue()
        {
            var jobId = new JobId();

            var updateJobState = new FlowlysysUpdateJobStateMessage(jobId, JobState.Failed, DateTime.UtcNow, RetryAttempt: 3);

            Assert.Equal(3, updateJobState.RetryAttempt);
        }
    }

    public class Deserialize
    {
        [Fact]
        public void WithoutEndedAttempt_LeavesEndedAttemptUnset()
        {
            var json = $$"""{"JobId":{"InnerId":"{{Guid.NewGuid()}}"},"JobState":"Completed","TimeStamp":"2026-04-19T12:00:00Z","RetryAttempt":0}""";

            var updateJobState = JsonSerializer.Deserialize<FlowlysysUpdateJobStateMessage>(json)!;

            Assert.Equal(JobState.Completed, updateJobState.JobState);
            Assert.Null(updateJobState.EndedAttempt);
        }

        [Fact]
        public void WithEndedAttempt_RoundTripsEndedAttempt()
        {
            var updateJobState = new FlowlysysUpdateJobStateMessage(new JobId(), JobState.Completed, DateTime.UtcNow, EndedAttempt: 3);

            var deserialized = JsonSerializer.Deserialize<FlowlysysUpdateJobStateMessage>(JsonSerializer.Serialize(updateJobState))!;

            Assert.Equal(3, deserialized.EndedAttempt);
        }
    }

    public class Equality
    {
        [Fact]
        public void TwoInstancesWithSameValues_AreEqual()
        {
            var jobId = new JobId();
            var timeStamp = new DateTime(2026, 4, 19);

            var first = new FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, timeStamp, 2);
            var second = new FlowlysysUpdateJobStateMessage(jobId, JobState.Completed, timeStamp, 2);

            Assert.Equal(first, second);
        }
    }
}

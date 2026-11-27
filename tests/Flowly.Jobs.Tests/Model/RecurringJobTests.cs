using Flowly.Jobs.Model;

namespace Flowly.Jobs.Tests.Model;

public class RecurringJobTests
{
    public class IsDue
    {
        [Fact]
        public void WhenStartedButNotCompleted_ReturnsFalse()
        {
            var recurringJob = new RecurringJob(
                jobId: Guid.NewGuid(),
                jobTypeName: "JobType",
                description: "desc",
                cronExpression: "* * * * *",
                created: DateTimeOffset.UtcNow.AddHours(-1),
                started: DateTimeOffset.UtcNow.AddMinutes(-10),
                completed: null);

            Assert.False(recurringJob.IsDue());
        }

        [Fact]
        public void WhenNextOccurrenceInThePast_ReturnsTrue()
        {
            var recurringJob = new RecurringJob(
                jobId: Guid.NewGuid(),
                jobTypeName: "JobType",
                description: "desc",
                cronExpression: "* * * * *",
                created: DateTimeOffset.UtcNow.AddHours(-1),
                started: null,
                completed: null);

            Assert.True(recurringJob.IsDue());
        }

        [Fact]
        public void WhenCompletedLongAgoAndCronMatchesEveryMinute_ReturnsTrue()
        {
            var recurringJob = new RecurringJob(
                jobId: Guid.NewGuid(),
                jobTypeName: "JobType",
                description: "desc",
                cronExpression: "* * * * *",
                created: DateTimeOffset.UtcNow.AddHours(-2),
                started: DateTimeOffset.UtcNow.AddHours(-2),
                completed: DateTimeOffset.UtcNow.AddMinutes(-5));

            Assert.True(recurringJob.IsDue());
        }

        [Fact]
        public void WhenCreatedInTheFuture_ReturnsFalse()
        {
            var farFuture = DateTimeOffset.UtcNow.AddYears(10);

            var recurringJob = new RecurringJob(
                jobId: Guid.NewGuid(),
                jobTypeName: "JobType",
                description: "desc",
                cronExpression: "0 2 * * *",
                created: farFuture,
                started: null,
                completed: null);

            Assert.False(recurringJob.IsDue());
        }

        [Fact]
        public void WithSixFieldCronExpression_ParsesAsIncludeSeconds()
        {
            var recurringJob = new RecurringJob(
                jobId: Guid.NewGuid(),
                jobTypeName: "JobType",
                description: "desc",
                cronExpression: "* * * * * *",
                created: DateTimeOffset.UtcNow.AddHours(-1),
                started: null,
                completed: null);

            Assert.True(recurringJob.IsDue());
        }
    }

    public class IsTriggerPending
    {
        [Fact]
        public void WithoutRecordedTrigger_ReturnsFalse()
            => Assert.False(MakeJob(null).IsTriggerPending(DateTimeOffset.UtcNow));

        [Fact]
        public void WithTriggerRecordedJustNow_ReturnsTrue()
        {
            var now = DateTimeOffset.UtcNow;

            Assert.True(MakeJob(now).IsTriggerPending(now.AddSeconds(5)));
        }

        [Fact]
        public void WithTriggerRecordedLongerAgoThanTheExpiry_ReturnsFalse()
        {
            var now = DateTimeOffset.UtcNow;

            Assert.False(MakeJob(now - RecurringJob.TriggerExpiry).IsTriggerPending(now));
        }

        [Fact]
        public void WithTriggerRecordedJustWithinTheExpiry_ReturnsTrue()
        {
            var now = DateTimeOffset.UtcNow;

            Assert.True(MakeJob(now - RecurringJob.TriggerExpiry + TimeSpan.FromSeconds(1)).IsTriggerPending(now));
        }

        private static RecurringJob MakeJob(DateTimeOffset? triggered)
            => new(Guid.NewGuid(), "JobType", "desc", "* * * * *", DateTimeOffset.UtcNow.AddDays(-1), null, null, triggered);
    }

    public class Constructor
    {
        [Fact]
        public void StoresAllValues()
        {
            var jobId = Guid.NewGuid();
            var created = DateTimeOffset.UtcNow.AddHours(-2);
            var started = DateTimeOffset.UtcNow.AddHours(-1);
            var completed = DateTimeOffset.UtcNow.AddMinutes(-5);
            var triggered = DateTimeOffset.UtcNow.AddMinutes(-1);

            var recurringJob = new RecurringJob(
                jobId: jobId,
                jobTypeName: "JobType",
                description: "desc",
                cronExpression: "0 2 * * *",
                created: created,
                started: started,
                completed: completed,
                triggered: triggered);

            Assert.Equal(jobId, recurringJob.JobId);
            Assert.Equal("JobType", recurringJob.JobTypeName);
            Assert.Equal("desc", recurringJob.Description);
            Assert.Equal("0 2 * * *", recurringJob.CronExpression);
            Assert.Equal(created, recurringJob.Created);
            Assert.Equal(started, recurringJob.Started);
            Assert.Equal(completed, recurringJob.Completed);
            Assert.Equal(triggered, recurringJob.Triggered);
        }
    }
}

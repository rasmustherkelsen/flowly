using Flowly.Jobs.BackgroundServices;
using Flowly.Jobs.Model;
using Flowly.Jobs.Tests.Fakes;

namespace Flowly.Jobs.Tests.BackgroundServices;

public class RecurringJobSubmissionHoldTests
{
    public class IsHeld
    {
        [Fact]
        public void WithoutSubmission_IsFalse()
            => Assert.False(new RecurringJobSubmissionHold(new VirtualTimeProvider()).IsHeld(MakeJob()));

        [Fact]
        public void AfterASubmissionWithoutFailure_IsFalse()
        {
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(new VirtualTimeProvider());

            recurringJobSubmissionHold.Submitting(MakeJob());

            Assert.False(recurringJobSubmissionHold.IsHeld(MakeJob()));
        }
    }

    public class SubmissionFailed
    {
        [Fact]
        public void HoldsTheJobUntilTheHoldTimeHasElapsed()
        {
            var virtualTimeProvider = new VirtualTimeProvider();
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(virtualTimeProvider);
            recurringJobSubmissionHold.Submitting(MakeJob());
            recurringJobSubmissionHold.SubmissionFailed(MakeJob());

            virtualTimeProvider.Advance(RecurringJobSubmissionHold.HoldTime - TimeSpan.FromSeconds(1));
            Assert.True(recurringJobSubmissionHold.IsHeld(MakeJob()));

            virtualTimeProvider.Advance(TimeSpan.FromSeconds(1));
            Assert.False(recurringJobSubmissionHold.IsHeld(MakeJob()));
        }

        [Fact]
        public void ReleasesTheJobWhenItsRecordShowsThatItRan()
        {
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(new VirtualTimeProvider());

            recurringJobSubmissionHold.SubmissionFailed(MakeJob());

            Assert.False(recurringJobSubmissionHold.IsHeld(MakeJob(Created.AddMinutes(5), Created.AddMinutes(6))));
        }

        [Fact]
        public void DoesNotHoldOtherJobs()
        {
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(new VirtualTimeProvider());

            recurringJobSubmissionHold.SubmissionFailed(MakeJob());

            Assert.False(recurringJobSubmissionHold.IsHeld(new RecurringJob(Guid.NewGuid(), "OtherJob", "Other job", "* * * * *", Created, null, null)));
        }
    }

    public class DatabaseRecovered
    {
        [Fact]
        public void HoldsAJobSubmittedBeforeTheOutageWhoseRecordIsUnchanged()
        {
            var virtualTimeProvider = new VirtualTimeProvider();
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(virtualTimeProvider);
            recurringJobSubmissionHold.Submitting(MakeJob());
            virtualTimeProvider.Advance(TimeSpan.FromHours(1));

            recurringJobSubmissionHold.DatabaseRecovered();

            Assert.True(recurringJobSubmissionHold.IsHeld(MakeJob()));
        }

        [Fact]
        public void DoesNotHoldAJobThatWasNotSubmitted()
        {
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(new VirtualTimeProvider());

            recurringJobSubmissionHold.DatabaseRecovered();

            Assert.False(recurringJobSubmissionHold.IsHeld(MakeJob()));
        }

        [Fact]
        public void RepeatedRecoveries_DoNotExtendTheHold()
        {
            var virtualTimeProvider = new VirtualTimeProvider();
            var recurringJobSubmissionHold = new RecurringJobSubmissionHold(virtualTimeProvider);
            recurringJobSubmissionHold.Submitting(MakeJob());
            recurringJobSubmissionHold.DatabaseRecovered();

            virtualTimeProvider.Advance(RecurringJobSubmissionHold.HoldTime / 2);
            recurringJobSubmissionHold.DatabaseRecovered();
            virtualTimeProvider.Advance(RecurringJobSubmissionHold.HoldTime / 2);

            Assert.False(recurringJobSubmissionHold.IsHeld(MakeJob()));
        }
    }

    private static readonly DateTimeOffset Created = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid JobId = Guid.NewGuid();

    private static RecurringJob MakeJob(DateTimeOffset? started = null, DateTimeOffset? completed = null)
        => new(JobId, "TestJob", "Test job", "* * * * *", Created, started, completed);
}

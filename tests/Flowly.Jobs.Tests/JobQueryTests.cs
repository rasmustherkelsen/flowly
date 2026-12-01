namespace Flowly.Jobs.Tests;

public class JobQueryTests
{
    public class ForUser
    {
        [Fact]
        public void SetsSubmittedByAndLeavesFiltersUnset()
        {
            var jobQuery = JobQuery.ForUser("user-1");

            Assert.Equal("user-1", jobQuery.SubmittedBy);
            Assert.Null(jobQuery.CorrelationId);
            Assert.False(jobQuery.WithoutCorrelationId);
            Assert.Null(jobQuery.JobTypeName);
            Assert.Null(jobQuery.States);
            Assert.Equal(0, jobQuery.Skip);
            Assert.Null(jobQuery.Take);
            Assert.False(jobQuery.IncludeTotalCount);
        }

        [Fact]
        public void WithNull_Throws()
            => Assert.Throws<ArgumentNullException>(() => JobQuery.ForUser(null!));

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void WithEmptyOrWhitespace_Throws(string submittedBy)
            => Assert.Throws<ArgumentException>(() => JobQuery.ForUser(submittedBy));

        [Fact]
        public void WithExpression_KeepsSubmittedBy()
        {
            var jobQuery = JobQuery.ForUser("user-1") with { CorrelationId = "batch-1" };

            Assert.Equal("user-1", jobQuery.SubmittedBy);
            Assert.Equal("batch-1", jobQuery.CorrelationId);
        }
    }

    public class All
    {
        [Fact]
        public void LeavesSubmittedByNull()
            => Assert.Null(JobQuery.All().SubmittedBy);
    }

    public class CorrelationId
    {
        [Fact]
        public void WithWithoutCorrelationIdSet_Throws()
            => Assert.Throws<ArgumentException>(() => JobQuery.All() with { WithoutCorrelationId = true, CorrelationId = "batch-1" });
    }

    public class WithoutCorrelationId
    {
        [Fact]
        public void WithCorrelationIdSet_Throws()
            => Assert.Throws<ArgumentException>(() => JobQuery.All() with { CorrelationId = "batch-1", WithoutCorrelationId = true });

        [Fact]
        public void WithCorrelationIdNull_IsAllowed()
            => Assert.True((JobQuery.All() with { CorrelationId = null, WithoutCorrelationId = true }).WithoutCorrelationId);
    }

    public class Skip
    {
        [Fact]
        public void WithNegativeValue_Throws()
            => Assert.Throws<ArgumentOutOfRangeException>(() => JobQuery.All() with { Skip = -1 });
    }

    public class Take
    {
        [Fact]
        public void WithNegativeValue_Throws()
            => Assert.Throws<ArgumentOutOfRangeException>(() => JobQuery.All() with { Take = -1 });

        [Fact]
        public void WithZero_IsAllowed()
            => Assert.Equal(0, (JobQuery.All() with { Take = 0 }).Take);
    }
}

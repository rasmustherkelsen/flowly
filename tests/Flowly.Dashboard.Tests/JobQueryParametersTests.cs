using Flowly.Jobs;

namespace Flowly.Dashboard.Tests;

public class JobQueryParametersTests
{
    public class TryParse
    {
        [Fact]
        public void WithoutParameters_ReturnsAQueryForAllJobs()
        {
            var parsed = JobQueryParameters.TryParse(null, null, false, null, null, null, null, 1000, out var jobQuery, out var error);

            Assert.True(parsed);
            Assert.Null(error);
            Assert.Equal(JobQuery.All(), jobQuery);
        }

        [Fact]
        public void WithASubmitter_ReturnsAQueryForThatUser()
        {
            JobQueryParameters.TryParse("user-1", null, false, null, null, null, null, 1000, out var jobQuery, out _);

            Assert.Equal("user-1", jobQuery!.SubmittedBy);
        }

        [Fact]
        public void WithBlankTextFilters_DoesNotFilter()
        {
            JobQueryParameters.TryParse(" ", " ", false, " ", [""], null, null, 1000, out var jobQuery, out _);

            Assert.Equal(JobQuery.All(), jobQuery);
        }

        [Fact]
        public void WithStatesInAnyCase_ParsesThemOnce()
        {
            JobQueryParameters.TryParse(null, null, false, null, ["failed", "FAILED", "Created"], null, null, 1000, out var jobQuery, out _);

            Assert.Equal([JobState.Failed, JobState.Created], jobQuery!.States);
        }

        [Fact]
        public void WithTake_RequestsTheTotalCount()
        {
            JobQueryParameters.TryParse(null, null, false, null, null, 40, 20, 1000, out var jobQuery, out _);

            Assert.Equal(40, jobQuery!.Skip);
            Assert.Equal(20, jobQuery.Take);
            Assert.True(jobQuery.IncludeTotalCount);
        }

        [Theory]
        [InlineData("Started,Completed")]
        [InlineData("3")]
        [InlineData("Unknown")]
        public void WithAnInvalidState_ReturnsAnError(string state)
        {
            var parsed = JobQueryParameters.TryParse(null, null, false, null, [state], null, null, 1000, out var jobQuery, out var error);

            Assert.False(parsed);
            Assert.Null(jobQuery);
            Assert.Contains(state, error);
        }

        [Fact]
        public void WithATakeAboveTheMaximum_ReturnsAnError()
        {
            var parsed = JobQueryParameters.TryParse(null, null, false, null, null, null, 11, 10, out _, out var error);

            Assert.False(parsed);
            Assert.Equal("take must be between 1 and 10.", error);
        }

        [Fact]
        public void WithANegativeSkip_ReturnsAnError()
        {
            var parsed = JobQueryParameters.TryParse(null, null, false, null, null, -1, null, 1000, out _, out var error);

            Assert.False(parsed);
            Assert.Equal("skip must be zero or greater.", error);
        }

        [Fact]
        public void WithCorrelationIdAndWithoutCorrelationId_ReturnsAnError()
        {
            var parsed = JobQueryParameters.TryParse(null, "batch-7", true, null, null, null, null, 1000, out _, out var error);

            Assert.False(parsed);
            Assert.Equal("correlationId cannot be combined with withoutCorrelationId.", error);
        }
    }
}

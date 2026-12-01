namespace Flowly.Jobs.Tests;

public class JobGroupInfoTests
{
    public class TotalCount
    {
        [Fact]
        public void IsSumOfStateCounts()
            => Assert.Equal(10, new JobGroupInfo("batch-1", "Job", DateTimeOffset.UtcNow, 1, 2, 3, 4).TotalCount);
    }
}

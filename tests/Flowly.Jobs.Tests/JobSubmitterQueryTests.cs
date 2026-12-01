namespace Flowly.Jobs.Tests;

public class JobSubmitterQueryTests
{
    public class Skip
    {
        [Fact]
        public void WithNegativeValue_Throws()
            => Assert.Throws<ArgumentOutOfRangeException>(() => new JobSubmitterQuery { Skip = -1 });
    }

    public class Take
    {
        [Fact]
        public void WithNegativeValue_Throws()
            => Assert.Throws<ArgumentOutOfRangeException>(() => new JobSubmitterQuery { Take = -1 });

        [Fact]
        public void WithZero_IsAllowed()
            => Assert.Equal(0, new JobSubmitterQuery { Take = 0 }.Take);
    }
}

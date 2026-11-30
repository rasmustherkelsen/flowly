namespace Flowly.Jobs.Tests;

public class JobStartTimeoutAttributeTests
{
    public class Constructor
    {
        [Fact]
        public void WithValidTimeSpan_SetsStartTimeout()
        {
            var jobStartTimeoutAttribute = new JobStartTimeoutAttribute("7.00:00:00");

            Assert.Equal(TimeSpan.FromDays(7), jobStartTimeoutAttribute.StartTimeout);
        }

        [Fact]
        public void WithMaxStartTimeout_SetsStartTimeout()
        {
            var jobStartTimeoutAttribute = new JobStartTimeoutAttribute("3650.00:00:00");

            Assert.Equal(JobStartTimeoutAttribute.MaxStartTimeout, jobStartTimeoutAttribute.StartTimeout);
        }

        [Theory]
        [InlineData("not a timespan")]
        [InlineData("00:00:00")]
        [InlineData("-01:00:00")]
        [InlineData("3651.00:00:00")]
        public void WithInvalidValue_ThrowsArgumentException(string startTimeout)
        {
            Assert.Throws<ArgumentException>(() => new JobStartTimeoutAttribute(startTimeout));
        }
    }

    public class Resolve
    {
        [Fact]
        public void WithAttribute_ReturnsItsStartTimeout()
        {
            Assert.Equal(TimeSpan.FromHours(2), JobStartTimeoutAttribute.Resolve(typeof(ShortStartTimeoutJobMessage)));
        }

        [Fact]
        public void WithoutAttribute_ReturnsOneDay()
        {
            Assert.Equal(TimeSpan.FromDays(1), JobStartTimeoutAttribute.Resolve(typeof(PlainJobMessage)));
        }
    }

    [JobStartTimeout("02:00:00")]
    private record ShortStartTimeoutJobMessage(string Description, string JobTypeName) : IJobMessage;

    private record PlainJobMessage(string Description, string JobTypeName) : IJobMessage;
}

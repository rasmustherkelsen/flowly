using Flowly.Jobs.Senders;

namespace Flowly.Jobs.Tests.Senders;

public class JobSubmitValuesTests
{
    public class ValidateCorrelationId
    {
        [Theory]
        [InlineData(null)]
        [InlineData("batch-1")]
        [InlineData("a b ~")]
        public void WithValidValue_DoesNotThrow(string? correlationId)
            => JobSubmitValues.ValidateCorrelationId(correlationId, "jobSubmitOptions");

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("batch-é")]
        [InlineData("batch\t1")]
        public void WithInvalidValue_ThrowsArgumentExceptionNamingTheParameter(string correlationId)
        {
            var argumentException = Assert.Throws<ArgumentException>(() => JobSubmitValues.ValidateCorrelationId(correlationId, "jobSubmitOptions"));

            Assert.Equal("jobSubmitOptions", argumentException.ParamName);
        }

        [Fact]
        public void WithTooLongValue_ThrowsArgumentException()
            => Assert.Throws<ArgumentException>(() => JobSubmitValues.ValidateCorrelationId(new string('a', JobSubmitOptions.CorrelationIdMaxLength + 1), "jobSubmitOptions"));
    }

    public class ValidateSubmittedBy
    {
        [Theory]
        [InlineData(null)]
        [InlineData("user-1")]
        [InlineData("jörgen")]
        public void WithValidValue_DoesNotThrow(string? submittedBy)
            => JobSubmitValues.ValidateSubmittedBy(submittedBy, "jobSubmitOptions");

        [Theory]
        [InlineData("")]
        [InlineData(" ")]
        [InlineData("user\u00001")]
        public void WithInvalidValue_ThrowsArgumentException(string submittedBy)
            => Assert.Throws<ArgumentException>(() => JobSubmitValues.ValidateSubmittedBy(submittedBy, "jobSubmitOptions"));

        [Fact]
        public void WithTooLongValue_ThrowsArgumentException()
            => Assert.Throws<ArgumentException>(() => JobSubmitValues.ValidateSubmittedBy(new string('u', JobSubmitOptions.SubmittedByMaxLength + 1), "jobSubmitOptions"));
    }

    public class NullIfInvalidSubmittedBy
    {
        [Fact]
        public void WithValidValue_ReturnsIt()
            => Assert.Equal("user-1", JobSubmitValues.NullIfInvalidSubmittedBy("user-1"));

        [Theory]
        [InlineData(null)]
        [InlineData(" ")]
        [InlineData("user\u00001")]
        public void WithInvalidValue_ReturnsNull(string? submittedBy)
            => Assert.Null(JobSubmitValues.NullIfInvalidSubmittedBy(submittedBy));
    }

    public class NullIfInvalidCorrelationId
    {
        [Fact]
        public void WithValidValue_ReturnsIt()
            => Assert.Equal("batch-1", JobSubmitValues.NullIfInvalidCorrelationId("batch-1"));

        [Theory]
        [InlineData(null)]
        [InlineData(" ")]
        [InlineData("batch-é")]
        public void WithInvalidValue_ReturnsNull(string? correlationId)
            => Assert.Null(JobSubmitValues.NullIfInvalidCorrelationId(correlationId));
    }
}

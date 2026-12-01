namespace Flowly.Jobs.Tests;

public class IJobMessageContextTests
{
    public class JobIdProperty
    {
        [Fact]
        public void WithImplementationNotDeclaringJobId_ThrowsNotSupportedExceptionNamingImplementationAndProperty()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext = new MinimalJobMessageContext(new SampleJobMessage("x"));

            var notSupportedException = Assert.Throws<NotSupportedException>(() => jobMessageContext.JobId);

            Assert.Contains(nameof(MinimalJobMessageContext), notSupportedException.Message);
            Assert.Contains("JobId", notSupportedException.Message);
        }
    }

    public class Properties
    {
        [Fact]
        public void WithImplementationNotDeclaringProperties_ReturnsEmptyMessageProperties()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext = new MinimalJobMessageContext(new SampleJobMessage("x"));

            Assert.Same(MessageProperties.Empty, jobMessageContext.Properties);
            Assert.Empty(jobMessageContext.Properties.CustomProperties);
        }
    }

    public class SubmittedBy
    {
        [Fact]
        public void WithImplementationNotDeclaringSubmittedBy_ReturnsSubmittedByOfProperties()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext = new PropertiesJobMessageContext(new SampleJobMessage("x"), new MessageProperties("m", "c") { SubmittedBy = "user-1" });

            Assert.Equal("user-1", jobMessageContext.SubmittedBy);
        }

        [Fact]
        public void WithImplementationNotDeclaringProperties_ReturnsNull()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext = new MinimalJobMessageContext(new SampleJobMessage("x"));

            Assert.Null(jobMessageContext.SubmittedBy);
        }
    }

    public class CorrelationId
    {
        [Fact]
        public void ReturnsCorrelationIdOfProperties()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext = new PropertiesJobMessageContext(new SampleJobMessage("x"), new MessageProperties("m", "batch-1"));

            Assert.Equal("batch-1", jobMessageContext.CorrelationId);
        }

        [Fact]
        public void WithEmptyCorrelationIdInProperties_ReturnsNull()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext = new PropertiesJobMessageContext(new SampleJobMessage("x"), new MessageProperties("m", string.Empty));

            Assert.Null(jobMessageContext.CorrelationId);
        }
    }

    private record SampleJobMessage(string Payload) : IJobMessage
    {
        public string Description => "sample";

        public string JobTypeName => "SampleJob";
    }

    private sealed class MinimalJobMessageContext(SampleJobMessage message) : IJobMessageContext<SampleJobMessage>
    {
        public SampleJobMessage Message => message;

        public CancellationToken CancellationToken => CancellationToken.None;

        public Task SaveState<TState>(TState state) where TState : class => Task.CompletedTask;
    }

    private sealed class PropertiesJobMessageContext(SampleJobMessage message, MessageProperties properties) : IJobMessageContext<SampleJobMessage>
    {
        public SampleJobMessage Message => message;

        public MessageProperties Properties => properties;

        public CancellationToken CancellationToken => CancellationToken.None;

        public Task SaveState<TState>(TState state) where TState : class => Task.CompletedTask;
    }
}

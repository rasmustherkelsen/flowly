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
}

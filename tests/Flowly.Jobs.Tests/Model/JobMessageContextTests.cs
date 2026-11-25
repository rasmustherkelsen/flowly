using Flowly.Jobs.Messages;
using Flowly.Jobs.Model;
using Flowly.Jobs.Tests.Fakes;

namespace Flowly.Jobs.Tests.Model;

public class JobMessageContextTests
{
    public class Message
    {
        [Fact]
        public void ReturnsConstructorMessage()
        {
            var jobId = new JobId();
            var fakeMessageSender = new FakeMessageSender();
            var jobMessageContext = new JobMessageContext<SampleJobMessage>(jobId, new SampleJobMessage("abc"), fakeMessageSender, CancellationToken.None);

            var retrievedMessage = jobMessageContext.Message;

            Assert.Equal("abc", retrievedMessage.Payload);
        }
    }

    public class JobIdProperty
    {
        [Fact]
        public void ReturnsConstructorJobIdThroughJobMessageContextInterface()
        {
            var jobId = new JobId();
            IJobMessageContext<SampleJobMessage> jobMessageContext =
                new JobMessageContext<SampleJobMessage>(jobId, new SampleJobMessage("x"), new FakeMessageSender(), CancellationToken.None);

            Assert.Same(jobId, jobMessageContext.JobId);
        }
    }

    public class Properties
    {
        [Fact]
        public void ReturnsConstructorPropertiesIncludingCustomPropertiesThroughJobMessageContextInterface()
        {
            var messageProperties = new MessageProperties("message-id", string.Empty, RetryCount: 2)
            {
                CustomProperties = new Dictionary<string, string> { ["tenant"] = "contoso" }
            };
            IJobMessageContext<SampleJobMessage> jobMessageContext =
                new JobMessageContext<SampleJobMessage>(new JobId(), new SampleJobMessage("x"), new FakeMessageSender(), CancellationToken.None, messageProperties);

            Assert.Same(messageProperties, jobMessageContext.Properties);
            Assert.Equal("contoso", jobMessageContext.Properties.CustomProperties["tenant"]);
        }

        [Fact]
        public void ReturnsSameInstanceThroughMessageContextInterface()
        {
            var messageProperties = new MessageProperties("message-id", string.Empty);
            var jobMessageContext =
                new JobMessageContext<SampleJobMessage>(new JobId(), new SampleJobMessage("x"), new FakeMessageSender(), CancellationToken.None, messageProperties);

            Assert.Same(messageProperties, ((IMessageContext<SampleJobMessage>)jobMessageContext).Properties);
            Assert.Same(messageProperties, ((IJobMessageContext<SampleJobMessage>)jobMessageContext).Properties);
        }

        [Fact]
        public void WithoutConstructorProperties_ReturnsEmptyMessageProperties()
        {
            IJobMessageContext<SampleJobMessage> jobMessageContext =
                new JobMessageContext<SampleJobMessage>(new JobId(), new SampleJobMessage("x"), new FakeMessageSender(), CancellationToken.None);

            Assert.Same(MessageProperties.Empty, jobMessageContext.Properties);
        }
    }

    public class CancellationTokenProperty
    {
        [Fact]
        public void ReturnsConstructorCancellationToken()
        {
            var jobId = new JobId();
            var fakeMessageSender = new FakeMessageSender();
            using var cancellationTokenSource = new CancellationTokenSource();
            var jobMessageContext = new JobMessageContext<SampleJobMessage>(jobId, new SampleJobMessage("x"), fakeMessageSender, cancellationTokenSource.Token);

            Assert.Equal(cancellationTokenSource.Token, jobMessageContext.CancellationToken);
        }
    }

    public class SaveState
    {
        [Fact]
        public async Task SendsUpdateCustomJobStateMessageWithGivenState()
        {
            var jobId = new JobId();
            var fakeMessageSender = new FakeMessageSender();
            var jobMessageContext = new JobMessageContext<SampleJobMessage>(jobId, new SampleJobMessage("x"), fakeMessageSender, CancellationToken.None);
            var customState = new SampleState(Step: 3);

            await jobMessageContext.SaveState(customState);

            var sentMessage = Assert.IsType<FlowlysysUpdateJobCustomStateMessage>(Assert.Single(fakeMessageSender.SentMessages));
            Assert.Equal(jobId, sentMessage.JobId);
            Assert.Same(customState, sentMessage.CustomState);
        }
    }

    private record SampleJobMessage(string Payload) : IJobMessage
    {
        public string Description => "sample";

        public string JobTypeName => "SampleJob";
    }

    private record SampleState(int Step);
}

using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Tests.MessageInfrastructure.Registration;

public class QueueAndStreamNameRegistryTests
{
    public class AddQueue
    {
        [Fact]
        public void WithTheNameOfAStreamOnTheSameProvider_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddStream("primary", "import", "AddMessageRecorder<Import>()");

            var exception = Assert.Throws<InvalidOperationException>(() => queueAndStreamNameRegistry.AddQueue("primary", "import", "AddJobSubmitter<Import>()"));

            Assert.Contains("'import' on provider 'primary'", exception.Message);
            Assert.Contains("as a message stream by AddMessageRecorder<Import>()", exception.Message);
            Assert.Contains("as a queue by AddJobSubmitter<Import>()", exception.Message);
        }

        [Fact]
        public void WithTheNameOfAStreamDifferingOnlyInCase_Throws()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddStream("primary", "Import", "AddMessageRecorder<Import>()");

            Assert.Throws<InvalidOperationException>(() => queueAndStreamNameRegistry.AddQueue("primary", "import", "AddJobSubmitter<Import>()"));
        }

        [Fact]
        public void WithTheNameOfAStreamOnAProviderDifferingOnlyInCase_Throws()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddStream("Primary", "import", "AddMessageRecorder<Import>()");

            Assert.Throws<InvalidOperationException>(() => queueAndStreamNameRegistry.AddQueue("primary", "import", "AddJobSubmitter<Import>()"));
        }

        [Fact]
        public void WithTheNameOfAStreamOnAnotherProvider_DoesNotThrow()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddStream("streams", "import", "AddMessageRecorder<Import>()");

            queueAndStreamNameRegistry.AddQueue("queues", "import", "AddJobSubmitter<Import>()");
        }

        [Fact]
        public void WithTheNameOfAnotherQueue_DoesNotThrow()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddQueue("primary", "import", "AddJobSubmitter<Import>()");

            queueAndStreamNameRegistry.AddQueue("primary", "import", "handler ImportHandler for Import");
        }
    }

    public class AddStream
    {
        [Fact]
        public void WithTheNameOfAQueueOnTheSameProvider_ThrowsNamingBothRegistrationsAndTheProvider()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddQueue("primary", "lookup", "AddCallSubmitter<Lookup>()");

            var exception = Assert.Throws<InvalidOperationException>(() => queueAndStreamNameRegistry.AddStream("primary", "lookup", "AddMessageRecorder<Lookup>()"));

            Assert.Contains("'lookup' on provider 'primary'", exception.Message);
            Assert.Contains("as a message stream by AddMessageRecorder<Lookup>()", exception.Message);
            Assert.Contains("as a queue by AddCallSubmitter<Lookup>()", exception.Message);
        }

        [Fact]
        public void WithTheNameOfAnotherStream_DoesNotThrow()
        {
            var queueAndStreamNameRegistry = new QueueAndStreamNameRegistry();
            queueAndStreamNameRegistry.AddStream("primary", "telemetry", "AddMessageRecorder<Telemetry>()");

            queueAndStreamNameRegistry.AddStream("primary", "telemetry", "AddMessageStreamHandler<Telemetry, TelemetryHandler>()");
        }
    }

    public class GetOrCreate
    {
        [Fact]
        public void CalledTwice_ReturnsTheSameRegistryRegisteredOnce()
        {
            var services = new ServiceCollection();

            var first = QueueAndStreamNameRegistry.GetOrCreate(services);
            var second = QueueAndStreamNameRegistry.GetOrCreate(services);

            Assert.Same(first, second);
            Assert.Single(services, s => s.ImplementationInstance is QueueAndStreamNameRegistry);
        }
    }
}

using Azure.Messaging.ServiceBus;
using Flowly.Transport;

namespace Flowly.AzureServiceBus.Tests;

public class ExecutionLaneProcessorTests
{
    public class ProcessMessage
    {
        [Fact]
        public async Task InPeekLockMode_CompletesMessageAfterHandlerFinishes()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver();
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            var handlerInvoked = false;
            executionLaneProcessor.ProcessMessage += (_, _) =>
            {
                handlerInvoked = true;
                return Task.CompletedTask;
            };

            await fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None));

            Assert.True(handlerInvoked);
            Assert.Equal(1, fakeServiceBusSessionReceiver.CompleteMessageCallCount);
        }

        [Fact]
        public async Task InPeekLockMode_WhenHandlerThrows_StillCompletesMessageAndPropagatesException()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver();
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            executionLaneProcessor.ProcessMessage += (_, _) => throw new InvalidOperationException("handler failure");

            await Assert.ThrowsAsync<InvalidOperationException>(() => fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None)));

            Assert.Equal(1, fakeServiceBusSessionReceiver.CompleteMessageCallCount);
        }

        [Fact]
        public async Task InPeekLockMode_WhenCompleteThrowsMessageLockLost_SwallowsException()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver
            {
                ExceptionToThrowOnComplete = new ServiceBusException("lock lost", ServiceBusFailureReason.MessageLockLost)
            };
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            executionLaneProcessor.ProcessMessage += (_, _) => Task.CompletedTask;

            await fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None));

            Assert.Equal(1, fakeServiceBusSessionReceiver.CompleteMessageCallCount);
        }

        [Fact]
        public async Task InPeekLockMode_WhenCompleteThrowsSessionLockLost_SwallowsException()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver
            {
                ExceptionToThrowOnComplete = new ServiceBusException("session lock lost", ServiceBusFailureReason.SessionLockLost)
            };
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            executionLaneProcessor.ProcessMessage += (_, _) => Task.CompletedTask;

            await fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None));

            Assert.Equal(1, fakeServiceBusSessionReceiver.CompleteMessageCallCount);
        }

        [Fact]
        public async Task InPeekLockMode_WhenCompleteThrowsOtherServiceBusException_Rethrows()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver
            {
                ExceptionToThrowOnComplete = new ServiceBusException("service busy", ServiceBusFailureReason.ServiceBusy)
            };
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            executionLaneProcessor.ProcessMessage += (_, _) => Task.CompletedTask;

            await Assert.ThrowsAsync<ServiceBusException>(() => fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None)));
        }

        [Fact]
        public async Task InReceiveAndDeleteMode_DoesNotCompleteMessage()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.ReceiveAndDelete);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver();
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            var handlerInvoked = false;
            executionLaneProcessor.ProcessMessage += (_, _) =>
            {
                handlerInvoked = true;
                return Task.CompletedTask;
            };

            await fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None));

            Assert.True(handlerInvoked);
            Assert.Equal(0, fakeServiceBusSessionReceiver.CompleteMessageCallCount);
        }

        [Fact]
        public async Task WhenUnsubscribedAndReplaced_InvokesOnlyNewHandler()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var fakeServiceBusSessionReceiver = new FakeServiceBusSessionReceiver();
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            var removedHandlerInvoked = false;
            var replacementHandlerInvoked = false;
            Func<IReceivedMessage, CancellationToken, Task> removedHandler = (_, _) =>
            {
                removedHandlerInvoked = true;
                return Task.CompletedTask;
            };
            executionLaneProcessor.ProcessMessage += removedHandler;
            executionLaneProcessor.ProcessMessage -= removedHandler;
            executionLaneProcessor.ProcessMessage += (_, _) =>
            {
                replacementHandlerInvoked = true;
                return Task.CompletedTask;
            };

            await fakeServiceBusSessionProcessor.DispatchMessage(
                new ProcessSessionMessageEventArgs(ServiceBusModelFactory.ServiceBusReceivedMessage(), fakeServiceBusSessionReceiver, CancellationToken.None));

            Assert.False(removedHandlerInvoked);
            Assert.True(replacementHandlerInvoked);
            Assert.Equal(1, fakeServiceBusSessionReceiver.CompleteMessageCallCount);
        }
    }

    public class ProcessError
    {
        [Fact]
        public async Task ForwardsExceptionAndFullyQualifiedNamespaceToSubscriber()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);
            ErrorDetails? capturedError = null;
            executionLaneProcessor.ProcessError += error =>
            {
                capturedError = error;
                return Task.CompletedTask;
            };
            var expectedException = new InvalidOperationException("session failure");

            await fakeServiceBusSessionProcessor.DispatchError(
                new ProcessErrorEventArgs(expectedException, ServiceBusErrorSource.Receive, "test.servicebus.windows.net", "lane-queue", CancellationToken.None));

            Assert.NotNull(capturedError);
            Assert.Same(expectedException, capturedError.Exception);
            Assert.Equal("test.servicebus.windows.net", capturedError.EndPoint);
        }
    }

    public class StartProcessing
    {
        [Fact]
        public async Task DelegatesToSessionProcessor()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);

            await executionLaneProcessor.StartProcessing();

            Assert.True(fakeServiceBusSessionProcessor.StartProcessingCalled);
        }
    }

    public class StopProcessing
    {
        [Fact]
        public async Task DelegatesToSessionProcessor()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);

            await executionLaneProcessor.StopProcessing();

            Assert.True(fakeServiceBusSessionProcessor.StopProcessingCalled);
        }
    }

    public class DisposeAsync
    {
        [Fact]
        public async Task ClosesTheWrappedSessionProcessor()
        {
            var fakeServiceBusSessionProcessor = new FakeServiceBusSessionProcessor(ServiceBusReceiveMode.PeekLock);
            var executionLaneProcessor = new ExecutionLaneProcessor(fakeServiceBusSessionProcessor);

            await executionLaneProcessor.DisposeAsync();

            Assert.True(fakeServiceBusSessionProcessor.CloseAsyncCalled);
        }
    }

    private const string EmulatorConnectionString = "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    private class FakeServiceBusSessionProcessor(ServiceBusReceiveMode receiveMode)
        : ServiceBusSessionProcessor(
            new ServiceBusClient(EmulatorConnectionString),
            "lane-queue",
            new ServiceBusSessionProcessorOptions { ReceiveMode = receiveMode, AutoCompleteMessages = false })
    {
        public bool StartProcessingCalled { get; private set; }
        public bool StopProcessingCalled { get; private set; }
        public bool CloseAsyncCalled { get; private set; }

        public Task DispatchMessage(ProcessSessionMessageEventArgs args) => OnProcessSessionMessageAsync(args);

        public Task DispatchError(ProcessErrorEventArgs args) => OnProcessErrorAsync(args);

        public override Task StartProcessingAsync(CancellationToken cancellationToken = default)
        {
            StartProcessingCalled = true;
            return Task.CompletedTask;
        }

        public override Task StopProcessingAsync(CancellationToken cancellationToken = default)
        {
            StopProcessingCalled = true;
            return Task.CompletedTask;
        }

        public override Task CloseAsync(CancellationToken cancellationToken = default)
        {
            CloseAsyncCalled = true;
            return Task.CompletedTask;
        }
    }

    private class FakeServiceBusSessionReceiver : ServiceBusSessionReceiver
    {
        public int CompleteMessageCallCount { get; private set; }
        public Exception? ExceptionToThrowOnComplete { get; init; }

        public override Task CompleteMessageAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken = default)
        {
            CompleteMessageCallCount++;
            if (ExceptionToThrowOnComplete is not null) throw ExceptionToThrowOnComplete;
            return Task.CompletedTask;
        }
    }
}

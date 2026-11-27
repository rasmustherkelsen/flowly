using Flowly.Dashboard.Tests.Fakes;
using Flowly.Jobs;
using Flowly.Jobs.Model;
using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Dashboard.Tests;

public class SubmitterDispatcherTests
{
    public class Submitters
    {
        [Fact]
        public void IncludesMessageEventCallAndJobSubmitters()
        {
            var submitterDispatcher = CreateSubmitterDispatcher(
                new DeferredSubmitterRegistration(typeof(OrderMessage), "order", SubmitterKind.Message),
                new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Event),
                new DeferredSubmitterRegistration(typeof(GetOrderTotal), "get-order-total", SubmitterKind.Call),
                new DeferredSubmitterRegistration(typeof(ImportOrders), "import-orders", SubmitterKind.Job));

            Assert.Equal(
                [SubmitterKind.Message, SubmitterKind.Event, SubmitterKind.Call, SubmitterKind.Job],
                submitterDispatcher.Submitters.Select(submitterInfo => submitterInfo.Kind));
        }

        [Fact]
        public void LeavesOutStreamSubmitters()
        {
            var submitterDispatcher = CreateSubmitterDispatcher(
                new DeferredSubmitterRegistration(typeof(OrderRecorded), "order-recorded", SubmitterKind.Stream),
                new DeferredSubmitterRegistration(typeof(OrderMessage), "order", SubmitterKind.Message));

            Assert.Equal(typeof(OrderMessage), Assert.Single(submitterDispatcher.Submitters).MessageType);
        }
    }

    public class Dispatch
    {
        private readonly RecordingMessageSender _messageSender = new();
        private readonly RecordingEventSender _eventSender = new();
        private readonly RecordingMessageCaller _messageCaller = new();
        private readonly RecordingJobMessageSender _jobMessageSender = new();
        private readonly CancellationTokenSource _cancellationTokenSource = new();

        [Fact]
        public async Task ForAMessage_SendsItWithTheCancellationTokenAndReturnsNull()
        {
            var response = await DispatchPayload(nameof(OrderMessage), """{"orderId":7}""");

            Assert.Null(response);
            AssertOnlySubmission(new OrderMessage(7), _messageSender.Submissions);
        }

        [Fact]
        public async Task ForAStructMessage_SendsItAsItsOwnType()
        {
            await DispatchPayload(nameof(StructMessage), """{"orderId":7}""");

            AssertOnlySubmission(new StructMessage(7), _messageSender.Submissions);
        }

        [Fact]
        public async Task ForAnEvent_RaisesItWithTheCancellationTokenAndReturnsNull()
        {
            var response = await DispatchPayload(nameof(OrderPlaced), """{"orderId":7}""");

            Assert.Null(response);
            AssertOnlySubmission(new OrderPlaced(7), _eventSender.Submissions);
        }

        [Fact]
        public async Task ForACall_CallsWithTheCancellationTokenAndReturnsTheSerializedReturnValue()
        {
            _messageCaller.OnCall = () => Task.FromResult<object?>(new OrderTotal(12.5m));

            var response = await DispatchPayload(nameof(GetOrderTotal), """{"orderId":7}""");

            Assert.Equal("""{"amount":12.5}""", response);
            Assert.Equal(typeof(OrderTotal), Assert.Single(_messageCaller.ReturnTypes));
            AssertOnlySubmission(new GetOrderTotal(7), _messageCaller.Submissions);
        }

        [Fact]
        public async Task ForACallReturningADerivedType_SerializesTheRuntimeType()
        {
            _messageCaller.OnCall = () => Task.FromResult<object?>(new DiscountedOrderTotal(12.5m, "SPRING"));

            var response = await DispatchPayload(nameof(GetOrderTotal), """{"orderId":7}""");

            Assert.Contains("\"discountCode\":\"SPRING\"", response);
        }

        [Fact]
        public async Task ForACallReturningNull_ReturnsNull()
        {
            var response = await DispatchPayload(nameof(GetOrderTotal), """{"orderId":7}""");

            Assert.Null(response);
            AssertOnlySubmission(new GetOrderTotal(7), _messageCaller.Submissions);
        }

        [Fact]
        public async Task ForACallMessageWithoutAReturnType_ThrowsInvalidOperationException()
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => DispatchPayload(nameof(CallWithoutReturnType), "{}"));

            Assert.Contains(nameof(CallWithoutReturnType), exception.Message);
        }

        [Fact]
        public async Task ForAJob_QueuesItWithTheCancellationTokenAndReturnsTheSerializedJobId()
        {
            _jobMessageSender.OnQueueJob = () => Task.FromResult(new JobId(Guid.Parse("0c9b4f9e-6f8e-4c0c-9a53-0d6f2f3f7b11")));

            var response = await DispatchPayload(nameof(ImportOrders), """{"orderId":7}""");

            Assert.Equal("""{"innerId":"0c9b4f9e-6f8e-4c0c-9a53-0d6f2f3f7b11"}""", response);
            AssertOnlySubmission(new ImportOrders(7), _jobMessageSender.Submissions);
        }

        [Fact]
        public async Task ForAnUnknownTypeName_ThrowsKeyNotFoundException()
        {
            var exception = await Assert.ThrowsAsync<KeyNotFoundException>(() => DispatchPayload("Unknown", "{}"));

            Assert.Contains("Unknown", exception.Message);
            Assert.Empty(AllSubmissions());
        }

        [Fact]
        public async Task ForAStreamSubmitter_ThrowsKeyNotFoundException()
        {
            var exception = await Assert.ThrowsAsync<KeyNotFoundException>(() => DispatchPayload(
                nameof(OrderRecorded),
                """{"orderId":7}""",
                new DeferredSubmitterRegistration(typeof(OrderRecorded), "order-recorded", SubmitterKind.Stream)));

            Assert.Contains(nameof(OrderRecorded), exception.Message);
            Assert.Empty(AllSubmissions());
        }

        [Fact]
        public async Task ForAMessageSharingItsTypeNameWithAStreamSubmitterRegisteredFirst_SendsTheMessage()
        {
            await DispatchPayload(
                nameof(OrderMessage),
                """{"orderId":7}""",
                new DeferredSubmitterRegistration(typeof(StreamContracts.OrderMessage), "order-stream", SubmitterKind.Stream));

            AssertOnlySubmission(new OrderMessage(7), _messageSender.Submissions);
        }

        [Theory]
        [InlineData(nameof(OrderMessage))]
        [InlineData(nameof(OrderPlaced))]
        [InlineData(nameof(GetOrderTotal))]
        [InlineData(nameof(ImportOrders))]
        public async Task WhenTheSenderThrowsSynchronously_SurfacesTheOriginalException(string typeName)
        {
            var failure = new SenderFailedException();
            _messageSender.OnSend = () => throw failure;
            _eventSender.OnRaiseEvent = () => throw failure;
            _messageCaller.OnCall = () => throw failure;
            _jobMessageSender.OnQueueJob = () => throw failure;

            var exception = await Assert.ThrowsAsync<SenderFailedException>(() => DispatchPayload(typeName, """{"orderId":7}"""));

            Assert.Same(failure, exception);
        }

        [Theory]
        [InlineData(nameof(OrderMessage))]
        [InlineData(nameof(OrderPlaced))]
        [InlineData(nameof(GetOrderTotal))]
        [InlineData(nameof(ImportOrders))]
        public async Task WhenTheSenderFailsAsynchronously_SurfacesTheOriginalException(string typeName)
        {
            var failure = new SenderFailedException();
            _messageSender.OnSend = () => Task.FromException(failure);
            _eventSender.OnRaiseEvent = () => Task.FromException(failure);
            _messageCaller.OnCall = () => Task.FromException<object?>(failure);
            _jobMessageSender.OnQueueJob = () => Task.FromException<JobId>(failure);

            var exception = await Assert.ThrowsAsync<SenderFailedException>(() => DispatchPayload(typeName, """{"orderId":7}"""));

            Assert.Same(failure, exception);
        }

        private async Task<string?> DispatchPayload(string typeName, string payload, params DeferredSubmitterRegistration[] precedingRegistrations)
        {
            var submitterDispatcher = CreateSubmitterDispatcher(
            [
                .. precedingRegistrations,
                new DeferredSubmitterRegistration(typeof(OrderMessage), "order", SubmitterKind.Message),
                new DeferredSubmitterRegistration(typeof(StructMessage), "struct", SubmitterKind.Message),
                new DeferredSubmitterRegistration(typeof(OrderPlaced), "order-placed", SubmitterKind.Event),
                new DeferredSubmitterRegistration(typeof(GetOrderTotal), "get-order-total", SubmitterKind.Call),
                new DeferredSubmitterRegistration(typeof(CallWithoutReturnType), "call-without-return-type", SubmitterKind.Call),
                new DeferredSubmitterRegistration(typeof(ImportOrders), "import-orders", SubmitterKind.Job)
            ]);

            await using var serviceProvider = new ServiceCollection()
                .AddSingleton<IMessageSender>(_messageSender)
                .AddSingleton<IEventSender>(_eventSender)
                .AddSingleton<IMessageCaller>(_messageCaller)
                .AddSingleton<IJobMessageSender>(_jobMessageSender)
                .BuildServiceProvider();

            return await submitterDispatcher.Dispatch(typeName, payload, serviceProvider, _cancellationTokenSource.Token);
        }

        private void AssertOnlySubmission<TMessage>(TMessage message, IEnumerable<RecordedSubmission> submissionsOfExpectedSender)
        {
            var submission = Assert.Single(submissionsOfExpectedSender);

            Assert.Same(submission, Assert.Single(AllSubmissions()));
            Assert.Equal(typeof(TMessage), submission.MessageType);
            Assert.Equal(message, Assert.IsType<TMessage>(submission.Message));
            Assert.Equal(_cancellationTokenSource.Token, submission.CancellationToken);
            Assert.Null(submission.CustomProperties);
        }

        private IEnumerable<RecordedSubmission> AllSubmissions()
            => [.. _messageSender.Submissions, .. _eventSender.Submissions, .. _messageCaller.Submissions, .. _jobMessageSender.Submissions];
    }

    private static SubmitterDispatcher CreateSubmitterDispatcher(params DeferredSubmitterRegistration[] deferredSubmitterRegistrations)
    {
        var flowlySubmitterManifest = new FlowlySubmitterManifest();

        foreach (var deferredSubmitterRegistration in deferredSubmitterRegistrations)
        {
            flowlySubmitterManifest.Add(deferredSubmitterRegistration);
        }

        return new SubmitterDispatcher(flowlySubmitterManifest);
    }

    private record OrderMessage(int OrderId);

    private record OrderRecorded(int OrderId);

    private static class StreamContracts
    {
        internal record OrderMessage(int OrderId);
    }

    private readonly record struct StructMessage(int OrderId);

    private record OrderPlaced(int OrderId);

    private record GetOrderTotal(int OrderId) : IReturns<OrderTotal>;

    private record CallWithoutReturnType;

    private record OrderTotal(decimal Amount);

    private record DiscountedOrderTotal(decimal Amount, string DiscountCode) : OrderTotal(Amount);

    private record ImportOrders(int OrderId) : IJobMessage
    {
        public string Description => "Import orders";

        public string JobTypeName => nameof(ImportOrders);
    }

    private sealed class SenderFailedException : Exception;
}

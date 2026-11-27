using Flowly.MessageInfrastructure.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.InMemory.Tests;

public class InMemoryCallTests
{
    public class Call
    {
        [Fact]
        public async Task WithTwoSubmittersSharingAReturnType_InterleavedCallsEachGetTheirOwnReply()
        {
            var gate = new HandlerGate();
            using var host = await StartHost(
                flowly => flowly
                    .AddCallHandler<AskMessage, AskHandler>()
                    .AddCallHandler<AskSlowMessage, AskSlowHandler>()
                    .AddCallSubmitter<AskMessage>()
                    .AddCallSubmitter<AskSlowMessage>(),
                gate);
            var messageCaller = host.Services.GetRequiredService<IMessageCaller>();

            var slowCall = messageCaller.Call<AskSlowMessage, Reply>(new AskSlowMessage(1));
            var firstReply = await messageCaller.Call<AskMessage, Reply>(new AskMessage(2));
            var slowCallCompletedBeforeRelease = slowCall.IsCompleted;
            gate.Release();
            var slowReply = await slowCall;
            var secondReply = await messageCaller.Call<AskMessage, Reply>(new AskMessage(3));

            Assert.False(slowCallCompletedBeforeRelease);
            Assert.Equal(new Reply("ask", 2), firstReply);
            Assert.Equal(new Reply("ask-slow", 1), slowReply);
            Assert.Equal(new Reply("ask", 3), secondReply);

            await host.StopAsync();
        }

        [Fact]
        public async Task WithTwoSubmittersSharingAReturnType_ParallelCallsEachGetTheirOwnReply()
        {
            using var host = await StartHost(flowly => flowly
                .AddCallHandler<AskMessage, AskHandler>()
                .AddCallHandler<AskSlowMessage, AskSlowHandler>()
                .AddCallSubmitter<AskMessage>()
                .AddCallSubmitter<AskSlowMessage>());
            var messageCaller = host.Services.GetRequiredService<IMessageCaller>();

            var askCalls = Enumerable.Range(0, 50).Select(number => messageCaller.Call<AskMessage, Reply>(new AskMessage(number))).ToList();
            var askSlowCalls = Enumerable.Range(0, 50).Select(number => messageCaller.Call<AskSlowMessage, Reply>(new AskSlowMessage(number))).ToList();
            var askReplies = await Task.WhenAll(askCalls);
            var askSlowReplies = await Task.WhenAll(askSlowCalls);

            Assert.Equal(Enumerable.Range(0, 50).Select(number => new Reply("ask", number)), askReplies);
            Assert.Equal(Enumerable.Range(0, 50).Select(number => new Reply("ask-slow", number)), askSlowReplies);

            await host.StopAsync();
        }

        [Fact]
        public async Task WithThreeSubmittersAndOneOtherReturnType_EachGetsItsOwnReply()
        {
            using var host = await StartHost(flowly => flowly
                .AddCallHandler<AskMessage, AskHandler>()
                .AddCallHandler<AskSlowMessage, AskSlowHandler>()
                .AddCallHandler<CountMessage, CountHandler>()
                .AddCallSubmitter<AskMessage>()
                .AddCallSubmitter<CountMessage>()
                .AddCallSubmitter<AskSlowMessage>());
            var messageCaller = host.Services.GetRequiredService<IMessageCaller>();

            var askCall = messageCaller.Call<AskMessage, Reply>(new AskMessage(1));
            var countCall = messageCaller.Call<CountMessage, CountReply>(new CountMessage(2));
            var askSlowCall = messageCaller.Call<AskSlowMessage, Reply>(new AskSlowMessage(3));

            Assert.Equal(new Reply("ask", 1), await askCall);
            Assert.Equal(new CountReply(2), await countCall);
            Assert.Equal(new Reply("ask-slow", 3), await askSlowCall);

            await host.StopAsync();
        }

        [Fact]
        public async Task WithSubmittersOnDifferentProvidersSharingAReturnType_EachGetsItsOwnReply()
        {
            using var host = await StartHost(flowly => flowly
                .UseInMemory(SecondaryProviderName)
                .AddCallHandler<AskMessage, AskHandler>()
                .AddCallHandler<AskSecondaryMessage, AskSecondaryHandler>()
                .AddCallSubmitter<AskMessage>()
                .AddCallSubmitter<AskSecondaryMessage>());
            var messageCaller = host.Services.GetRequiredService<IMessageCaller>();

            var askCall = messageCaller.Call<AskMessage, Reply>(new AskMessage(1));
            var askSecondaryCall = messageCaller.Call<AskSecondaryMessage, Reply>(new AskSecondaryMessage(2));

            Assert.Equal(new Reply("ask", 1), await askCall);
            Assert.Equal(new Reply("ask-secondary", 2), await askSecondaryCall);

            await host.StopAsync();
        }

        [Fact]
        public async Task WithSubmitterRegisteredTwice_GetsItsReplyThroughOneConsumer()
        {
            using var host = await StartHost(flowly => flowly
                .AddCallHandler<AskMessage, AskHandler>()
                .AddCallSubmitter<AskMessage>()
                .AddCallSubmitter<AskMessage>());
            var messageCaller = host.Services.GetRequiredService<IMessageCaller>();

            var reply = await messageCaller.Call<AskMessage, Reply>(new AskMessage(1));

            Assert.Equal(new Reply("ask", 1), reply);
            Assert.Single(host.Services.GetServices<IHostedService>().OfType<CallReturnQueueBackgroundService<Reply>>());

            await host.StopAsync();
        }
    }

    private const string SecondaryProviderName = "secondary";

    private static async Task<IHost> StartHost(Action<IFlowlyBuilder> configure, HandlerGate? gate = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(gate ?? HandlerGate.Open());
        builder.AddFlowly(
            options =>
            {
                options.InstanceName = "caller";
                options.MessageCallTimeout = TimeSpan.FromSeconds(10);
            },
            flowly => configure(flowly.UseInMemory()));
        var host = builder.Build();

        await host.StartAsync();

        return host;
    }

    private sealed class HandlerGate
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Released => _released.Task;

        public static HandlerGate Open()
        {
            var gate = new HandlerGate();
            gate.Release();

            return gate;
        }

        public void Release() => _released.TrySetResult();
    }

    private record AskMessage(int Number) : IReturns<Reply>;

    private record AskSlowMessage(int Number) : IReturns<Reply>;

    [ProviderAffinity(SecondaryProviderName)]
    private record AskSecondaryMessage(int Number) : IReturns<Reply>;

    private record CountMessage(int Number) : IReturns<CountReply>;

    private record Reply(string Origin, int Number);

    private record CountReply(int Number);

    private sealed class AskHandler : CallHandler<AskMessage, Reply>
    {
        protected override Task<Reply> Handle(IMessageContext<AskMessage> messageContext)
            => Task.FromResult(new Reply("ask", messageContext.Message.Number));
    }

    private sealed class AskSlowHandler(HandlerGate gate) : CallHandler<AskSlowMessage, Reply>
    {
        protected override async Task<Reply> Handle(IMessageContext<AskSlowMessage> messageContext)
        {
            await gate.Released.WaitAsync(messageContext.CancellationToken);

            return new Reply("ask-slow", messageContext.Message.Number);
        }
    }

    private sealed class AskSecondaryHandler : CallHandler<AskSecondaryMessage, Reply>
    {
        protected override Task<Reply> Handle(IMessageContext<AskSecondaryMessage> messageContext)
            => Task.FromResult(new Reply("ask-secondary", messageContext.Message.Number));
    }

    private sealed class CountHandler : CallHandler<CountMessage, CountReply>
    {
        protected override Task<CountReply> Handle(IMessageContext<CountMessage> messageContext)
            => Task.FromResult(new CountReply(messageContext.Message.Number));
    }
}

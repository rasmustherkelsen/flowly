using Flowly.MessageInfrastructure.Senders;

namespace Flowly.Jobs.Tests.Fakes;

internal class FakeMessageSender : IMessageSender
{
    public List<object> SentMessages { get; } = [];
    public Func<object, Exception?> ExceptionFor { get; set; } = _ => null;

    public Task Send<TMessage>(TMessage message, CancellationToken cancellationToken = default, IReadOnlyDictionary<string, string>? customProperties = null)
    {
        var exception = ExceptionFor(message!);
        if (exception != null)
        {
            return Task.FromException(exception);
        }

        SentMessages.Add(message!);
        return Task.CompletedTask;
    }
}

using Microsoft.Extensions.DependencyInjection;

namespace Flowly.MessageInfrastructure.Registration;

internal sealed class QueueAndStreamNameRegistry
{
    private readonly List<NameUse> _uses = [];

    public void AddQueue(string providerName, string name, string registration)
        => Add(new NameUse(providerName, name, registration, IsStream: false));

    public void AddStream(string providerName, string name, string registration)
        => Add(new NameUse(providerName, name, registration, IsStream: true));

    internal static QueueAndStreamNameRegistry GetOrCreate(IServiceCollection services)
    {
        var existing = services
            .Select(s => s.ImplementationInstance)
            .OfType<QueueAndStreamNameRegistry>()
            .FirstOrDefault();

        if (existing is not null)
            return existing;

        var registry = new QueueAndStreamNameRegistry();
        services.AddSingleton(registry);
        return registry;
    }

    private void Add(NameUse use)
    {
        var clash = _uses.FirstOrDefault(existing => existing.IsStream != use.IsStream && existing.SharesNameAndProviderWith(use));

        if (clash is not null)
            throw new InvalidOperationException(DescribeClash(clash.IsStream ? clash : use, clash.IsStream ? use : clash));

        _uses.Add(use);
    }

    private static string DescribeClash(NameUse stream, NameUse queue)
        => $"The name '{queue.Name}' on provider '{queue.ProviderName}' is registered as a message stream by {stream.Registration} " +
           $"and as a queue by {queue.Registration}. A message stream and a queue cannot share a name on one provider: the transport treats " +
           "the name as a stream, so messages sent to the queue are appended to the stream and never reach a queue consumer (a job never runs, " +
           "a call never gets a reply). Use separate message contracts with different names for the stream and the queue, for example with [QueueName].";

    private sealed record NameUse(string ProviderName, string Name, string Registration, bool IsStream)
    {
        public bool SharesNameAndProviderWith(NameUse other)
            => string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase)
               && string.Equals(ProviderName, other.ProviderName, StringComparison.OrdinalIgnoreCase);
    }
}

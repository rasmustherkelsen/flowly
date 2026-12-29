using Flowly.Transport;

namespace Flowly.MessageInfrastructure.Registration;

internal sealed class MessageBusClientRegistry : IMessageBusClientRegistry
{
    private readonly Dictionary<string, (ITransportClient Client, RegisteredTransport Transport)> _entries
        = new(ProviderNames.Comparer);
    private readonly List<RegisteredTransport> _transports = [];
    private string? _primaryProviderName;

    public string PrimaryProviderName => _primaryProviderName
                                         ?? throw new InvalidOperationException(DescribeMissingPrimary());

    public void Register(string providerName, IMessageBusClient client, bool? createTopologyOverride)
        => Register(providerName, (ITransportClient)client, createTopologyOverride);

    public void Register(string providerName, ITransportClient client, bool? createTopologyOverride)
    {
        if (_entries.TryGetValue(providerName, out var existing))
            throw new InvalidOperationException(DescribeDuplicate(providerName, existing.Transport.Name));

        var isPrimary = client is IMessageBusClient && _primaryProviderName is null;
        var transport = new RegisteredTransport(providerName, isPrimary, createTopologyOverride);

        _entries[providerName] = (client, transport);
        _transports.Add(transport);

        if (isPrimary)
        {
            _primaryProviderName = providerName;
        }
    }

    public IMessageBusClient GetClient(string providerName)
        => this.GetClient<IMessageBusClient>(providerName);

    public ITransportClient GetTransportClient(string providerName)
    {
        if (_entries.TryGetValue(providerName, out var entry))
            return entry.Client;

        var available = string.Join(", ", _entries.Keys);

        throw new InvalidOperationException(
            $"No transport provider named '{providerName}' is registered. " +
            $"Available providers: {available}");
    }

    public bool IsRegistered(string providerName)
    {
        return _entries.ContainsKey(providerName);
    }

    public IReadOnlyList<RegisteredTransport> GetAll() => _transports;

    private static string DescribeDuplicate(string providerName, string registeredName)
        => registeredName == providerName
            ? $"A transport provider named '{providerName}' is already registered."
            : $"A transport provider named '{providerName}' cannot be registered because provider '{registeredName}' is already registered. " +
              "Provider names are case-insensitive, so names that differ only in case identify the same provider. Give each provider a distinct name.";

    private string DescribeMissingPrimary()
        => _entries.Count == 0
            ? "No transport providers have been registered. Call UseAzureServiceBus() or UseRabbitMq() before registering handlers or submitters."
            : "No registered transport provider supports queue-based messaging, so there is no primary provider. " +
              TransportClientCapability.DescribeRegistered(_entries.Values.Select(e => (e.Transport.Name, e.Client)));
}

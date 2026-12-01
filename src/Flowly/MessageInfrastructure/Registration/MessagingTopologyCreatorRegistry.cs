using Flowly.Transport;

namespace Flowly.MessageInfrastructure.Registration;

internal sealed class MessagingTopologyCreatorRegistry : IMessagingTopologyCreatorRegistry
{
    private readonly Dictionary<string, IMessagingTopologyCreator> _creators
        = new(ProviderNames.Comparer);

    public void Register(string providerName, IMessagingTopologyCreator creator)
    {
        _creators[providerName] = creator;
    }

    public IMessagingTopologyCreator? TryGetCreator(string providerName)
        => _creators.GetValueOrDefault(providerName);
}
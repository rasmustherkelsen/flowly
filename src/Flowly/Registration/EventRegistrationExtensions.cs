using Flowly.MessageInfrastructure.Events.Registration;
using Flowly.MessageInfrastructure.Registration;

namespace Flowly.Registration;

internal static class EventRegistrationExtensions
{
    public static IFlowlyBuilder AddEventRegistration(this IFlowlyBuilder flowlyBuilder, DeferredEventRegistration registration, string? providerName = null)
    {
        var resolvedProviderName = providerName ?? ProviderNameResolver.GetRegistry(flowlyBuilder.Services).PrimaryProviderName;
        QueueRegistrationExtensions.GetManifest(flowlyBuilder.Services, resolvedProviderName).AddEvent(registration);
        return flowlyBuilder;
    }
}

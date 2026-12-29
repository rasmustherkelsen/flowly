using Flowly.MessageInfrastructure.Registration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Registration;

internal static class QueueRegistrationExtensions
{
    public static IFlowlyBuilder AddQueueRegistration(this IFlowlyBuilder flowlyBuilder, DeferredQueueRegistration registration, string? providerName = null)
    {
        if (string.IsNullOrWhiteSpace(registration.QueueName))
            return flowlyBuilder;

        var resolvedProviderName = providerName ?? ProviderNameResolver.GetRegistry(flowlyBuilder.Services).PrimaryProviderName;
        GetManifest(flowlyBuilder.Services, resolvedProviderName).Add(registration);

        return flowlyBuilder;
    }

    public static IFlowlyBuilder AddQueueRegistration(this IFlowlyBuilder flowlyBuilder, string queueName, bool requiresSession = false, string? providerName = null)
    {
        return flowlyBuilder.AddQueueRegistration(new DeferredQueueRegistration(queueName, requiresSession), providerName);
    }

    internal static ProviderQueueManifest GetManifest(IServiceCollection services, string providerName)
        => TryGetManifest(services, providerName)
           ?? throw new InvalidOperationException(
               $"No queue manifest found for provider '{providerName}'. " +
               $"Ensure UseAzureServiceBus() or UseRabbitMq() with name: \"{providerName}\" was called.");

    internal static ProviderQueueManifest? TryGetManifest(IServiceCollection services, string providerName)
        => services
            .Select(s => s.ImplementationInstance)
            .OfType<ProviderQueueManifest>()
            .FirstOrDefault(manifest => ProviderNames.AreEqual(manifest.ProviderName, providerName));
}
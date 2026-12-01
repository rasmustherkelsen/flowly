using System.Runtime.CompilerServices;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Flowly.RabbitMQ;

/// <summary>
///     Provides extension methods for registering RabbitMQ message bus clients and related services with the Flowly
///     message infrastructure.
/// </summary>
public static class RabbitMqRegistration
{
    private const string TransportType = "RabbitMQ";
    private const string DefaultProviderName = "rabbitmq";

    /// <summary>
    ///     Registers a RabbitMQ message bus client with the default connection string (amqp://guest:guest@localhost:5672/).
    ///     A call that passes a single positional string, such as <c>UseRabbitMq("RabbitMQ")</c>, binds to the overload
    ///     that takes a connection, not to this one; to name the provider without choosing a connection, pass
    ///     <c>name:</c> explicitly.
    /// </summary>
    /// <param name="flowlyBuilder">A valid <see cref="IFlowlyBuilder" /> instance to register RabbitMQ with.</param>
    /// <param name="name">
    ///     Optional name for the RabbitMQ provider. Defaults to <c>rabbitmq</c> for the first provider; every further
    ///     provider needs an explicit name.
    /// </param>
    /// <param name="createTopology">Optional flag to indicate whether to create topology automatically. Defaults to null.</param>
    /// <param name="enableHealthCheck">Optional flag to enable health checks. Defaults to false.</param>
    /// <param name="maxMessageSizeBytes">Optional maximum message size in bytes. Defaults to null.</param>
    /// <param name="streamPort">
    ///     The RabbitMQ Stream protocol port, used only for partitioned-stream consumption (broker-coordinated
    ///     Single Active Consumer rebalancing). Defaults to <c>5552</c>, the broker's documented default. The
    ///     stream protocol is always assumed to be on the same host as the AMQP connection. Unless that host is
    ///     loopback, the broker's <c>stream.advertised_host</c> and <c>stream.advertised_port</c> must be addresses
    ///     this client can reach, because the consuming connection goes to the address the broker advertises.
    /// </param>
    /// <returns>The modified <see cref="IFlowlyBuilder" /> instance for further configuration.</returns>
    public static IFlowlyBuilder UseRabbitMq(
        this IFlowlyBuilder flowlyBuilder,
        string? name = null,
        bool? createTopology = null,
        bool enableHealthCheck = false,
        long? maxMessageSizeBytes = null,
        int streamPort = 5552)
    {
        return flowlyBuilder.RegisterRabbitMq("amqp://guest:guest@localhost:5672/", name, createTopology, enableHealthCheck, maxMessageSizeBytes, streamPort);
    }

    /// <summary>
    ///     Registers a RabbitMQ message bus client with the specified connection string. The connection string can be provided
    ///     directly or via configuration (e.g. appsettings.json or environment variables). A call that passes a single
    ///     positional string, such as <c>UseRabbitMq("RabbitMQ")</c> or <c>UseRabbitMq("RabbitMQ", enableHealthCheck: true)</c>,
    ///     binds to this overload and the string is the connection, never the provider name; the provider name is only set
    ///     through <paramref name="name" />.
    /// </summary>
    /// <param name="flowlyBuilder">A valid <see cref="IFlowlyBuilder" /> instance to register RabbitMQ with.</param>
    /// <param name="connection">
    ///     The actual connection string (an AMQP URI) or the name of a connection string in the
    ///     <c>ConnectionStrings</c> configuration section; a configured value takes precedence.
    /// </param>
    /// <param name="name">
    ///     Optional name for the RabbitMQ provider. Defaults to <c>rabbitmq</c> for the first provider; every further
    ///     provider needs an explicit name.
    /// </param>
    /// <param name="createTopology">Optional flag to indicate whether to create topology automatically. Defaults to null.</param>
    /// <param name="enableHealthCheck">Optional flag to enable health checks. Defaults to false.</param>
    /// <param name="maxMessageSizeBytes">Optional maximum message size in bytes. Defaults to null.</param>
    /// <param name="streamPort">
    ///     The RabbitMQ Stream protocol port, used only for partitioned-stream consumption (broker-coordinated
    ///     Single Active Consumer rebalancing). Defaults to <c>5552</c>, the broker's documented default. The
    ///     stream protocol is always assumed to be on the same host as the AMQP connection. Unless that host is
    ///     loopback, the broker's <c>stream.advertised_host</c> and <c>stream.advertised_port</c> must be addresses
    ///     this client can reach, because the consuming connection goes to the address the broker advertises.
    /// </param>
    /// <returns>The modified <see cref="IFlowlyBuilder" /> instance for further configuration.</returns>
    [OverloadResolutionPriority(1)]
    public static IFlowlyBuilder UseRabbitMq(
        this IFlowlyBuilder flowlyBuilder,
        string connection,
        string? name = null,
        bool? createTopology = null,
        bool enableHealthCheck = false,
        long? maxMessageSizeBytes = null,
        int streamPort = 5552)
    {
        var uri = flowlyBuilder.Configuration.GetConnectionString(connection) ?? connection;
        return flowlyBuilder.RegisterRabbitMq(uri, name, createTopology, enableHealthCheck, maxMessageSizeBytes, streamPort);
    }

    private static IFlowlyBuilder RegisterRabbitMq(
        this IFlowlyBuilder flowlyBuilder,
        string uri,
        string? name,
        bool? createTopology,
        bool enableHealthCheck,
        long? maxMessageSizeBytes,
        int streamPort)
    {
        var services = flowlyBuilder.Services;
        var clientRegistry = ProviderNameResolver.GetRegistry(services);

        var effectiveName = TransportRegistrationHelper.ResolveProviderName(
            clientRegistry.GetAll().Count,
            name,
            DefaultProviderName,
            "Secondary RabbitMQ providers must have an explicit name. Pass name: \"...\" to UseRabbitMq().");

        var streamQueueManifest = StreamQueueManifest.GetOrCreate(services);
        var connectionPool = new RabbitMqConnectionPool(uri, streamPort, streamQueueManifest);
        var messageBusClient = new RabbitMqMessageBusClient(connectionPool, maxMessageSizeBytes, streamQueueManifest);
        var topologyCreator = new RabbitMqMessagingTopologyCreator(connectionPool, streamQueueManifest);

        clientRegistry.Register(effectiveName, messageBusClient, createTopology);

        services.AddSingleton<IHostedService>(new RabbitMqConnectionLifetime(connectionPool, messageBusClient));
        services.AddSingleton<IHostedService>(serviceProvider => new RabbitMqClientLoggerBinding(messageBusClient, serviceProvider.GetRequiredService<ILoggerFactory>()));

        if (enableHealthCheck)
            services
                .AddHealthChecks()
                .AddCheck(
                    TransportRegistrationHelper.BuildHealthCheckName(DefaultProviderName, effectiveName),
                    new RabbitMqHealthCheck(connectionPool),
                    tags: ["rabbitmq"]);

        TransportRegistrationHelper.RegisterTopologyCreators(services, effectiveName, topologyCreator, topologyCreator);

        services.AddSingleton<IMessagingTopologyValidator>(
            new RabbitMqRetryTopologyValidator(effectiveName, connectionPool, streamQueueManifest));

        services.AddSingleton<IMessagingTopologyValidator>(
            new RabbitMqPartitionedStreamTopologyValidator(effectiveName, connectionPool, streamQueueManifest));

        TransportRegistrationHelper.RegisterProviderManifest(services, clientRegistry, effectiveName, TransportType);

        return flowlyBuilder;
    }
}
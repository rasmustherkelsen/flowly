using System.Buffers;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Azure;
using Azure.Provisioning;
using Azure.Provisioning.Primitives;
using Azure.Provisioning.ServiceBus;
using Flowly.MessageInfrastructure.Events.Registration;
using Flowly.MessageInfrastructure.Registration;
using Flowly.Transport;

namespace Flowly.AzureServiceBus.Aspire;

/// <summary>
///     Extension methods for integrating Flowly queue topology discovery with .NET Aspire Azure Service Bus resources.
/// </summary>
public static class FlowlyAzureServiceBusExtensions
{
    private const string AzureServiceBusTransportType = "AzureServiceBus";
    private const string QueueKind = "queue";
    private const string TopicKind = "topic";
    private const string SubscriptionKind = "sub";
    private const string DefaultRuleName = "$Default";
    private const int MaxResourceNameLength = 64;
    private const int ResourceNameHashByteCount = 4;
    private static readonly TimeSpan EmulatorMaxTimeToLive = TimeSpan.FromHours(1);

    /// <summary>
    ///     Discovers the messaging topology from the project's <see cref="IFlowlyConfiguration" /> class and
    ///     registers all required queues, topics, and subscriptions with the Azure Service Bus Aspire resource.
    ///     The project assembly is loaded in an isolated <see cref="System.Runtime.Loader.AssemblyLoadContext" /> at
    ///     AppHost startup so the project does not need to be referenced directly.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         When <paramref name="providerName" /> is omitted, provider selection follows this priority:
    ///     </para>
    ///     <list type="number">
    ///         <item>
    ///             <description>Azure Service Bus providers marked as primary.</description>
    ///         </item>
    ///         <item>
    ///             <description>Any Azure Service Bus provider, regardless of primary flag.</description>
    ///         </item>
    ///         <item>
    ///             <description>Any provider marked as primary.</description>
    ///         </item>
    ///         <item>
    ///             <description>All discovered providers.</description>
    ///         </item>
    ///     </list>
    ///     <para>
    ///         The project must be built before the AppHost starts; the method locates the most recently written
    ///         <c>.dll</c> under the project's <c>bin/</c> directory.
    ///     </para>
    ///     <para>
    ///         Queues, topics, and subscriptions get the time to live configured in Flowly
    ///         (<see cref="DefaultMessageTimeToLiveAttribute" />, 1 day by default), and subscriptions are configured with
    ///         Flowly's targeted SQL filter rule. Call reply queues are registered without Flowly's queue property overrides
    ///         so they keep the broker defaults. When the Service Bus resource runs as the emulator (<c>RunAsEmulator</c>,
    ///         whether called before or after this method), a time to live longer than one hour is capped at one hour when the
    ///         application starts, because the emulator does not accept a longer one. A real Azure Service Bus namespace keeps
    ///         the configured value.
    ///     </para>
    /// </remarks>
    /// <param name="serviceBus">The <see cref="AzureServiceBusResource" /> builder to register topology with.</param>
    /// <param name="project">
    ///     The <see cref="ProjectResource" /> whose compiled assembly is scanned for a
    ///     class that inherits <see cref="FlowlyDesignTimeFactory" /> and implements <see cref="IFlowlyConfiguration" />.
    /// </param>
    /// <param name="providerName">
    ///     Optional name of a specific Flowly provider to use when the project registers multiple providers
    ///     (e.g. <c>"AzureServiceBus"</c>). When <see langword="null" />, the provider is selected automatically
    ///     based on transport type and primary-provider priority.
    /// </param>
    /// <returns>
    ///     The same <paramref name="serviceBus" /> builder, with all discovered queues, topics, and
    ///     subscriptions registered, to allow further chaining.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the project assembly contains no class that both inherits <see cref="FlowlyDesignTimeFactory" />
    ///     and implements <see cref="IFlowlyConfiguration" />. Inline <c>AddFlowly()</c> configurations are not
    ///     supported — use the class-based pattern instead.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when <paramref name="providerName" /> is specified but no provider with that name is found in
    ///     the project assembly.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when the project has not been built and no assembly <c>.dll</c> exists under the project's
    ///     <c>bin/</c> directory.
    /// </exception>
    public static IResourceBuilder<AzureServiceBusResource> AddFlowly(
        this IResourceBuilder<AzureServiceBusResource> serviceBus,
        IResourceBuilder<ProjectResource> project,
        string? providerName = null)
    {
        var metadata = project.Resource.Annotations.OfType<IProjectMetadata>().Single();
        var assemblyPath = FindAssemblyPath(metadata.ProjectPath);
        var (queues, topics, subscriptions) = DiscoverFromAssembly(assemblyPath, providerName);
        serviceBus = RegisterQueues(serviceBus, queues);
        serviceBus = RegisterEvents(serviceBus, topics, subscriptions);
        return serviceBus;
    }

    private static IResourceBuilder<AzureServiceBusResource> RegisterQueues(
        IResourceBuilder<AzureServiceBusResource> serviceBus,
        IReadOnlyList<DeferredQueueRegistration> queues)
    {
        var annotation = GetOrCreateAnnotation(serviceBus);

        foreach (var queue in queues)
        {
            if (annotation.ContainsQueue(queue.QueueName))
                continue;

            var queueBuilder = serviceBus
                .AddServiceBusQueue(CreateResourceName(serviceBus, QueueKind, queue.QueueName), queueName: queue.QueueName);

            if (!queue.IsReplyQueue)
            {
                queueBuilder.WithProperties(q =>
                {
                    q.LockDuration = queue.LockDuration ?? TimeSpan.FromMinutes(5);
                    q.DefaultMessageTimeToLive = queue.DefaultMessageTimeToLive ?? TimeSpan.FromDays(1);
                    q.DeadLetteringOnMessageExpiration = queue.DeadLetterOnMessageExpiration ?? true;
                    q.RequiresSession = queue.RequiresSession;
                });
            }

            annotation.Add(queueBuilder);
        }

        return serviceBus;
    }

    private static IResourceBuilder<AzureServiceBusResource> RegisterEvents(
        IResourceBuilder<AzureServiceBusResource> serviceBus,
        IReadOnlyList<DiscoveredTopic> topics,
        IReadOnlyList<DeferredEventRegistration> subscriptions)
    {
        var annotation = GetOrCreateAnnotation(serviceBus);

        foreach (var topic in topics)
        {
            if (annotation.TryGetTopic(topic.TopicName, out var existingTopicBuilder))
            {
                if (topic.DefaultMessageTimeToLive.HasValue && annotation.TryMarkTopicTimeToLiveExplicit(topic.TopicName))
                    existingTopicBuilder.WithProperties(t => t.DefaultMessageTimeToLive = topic.DefaultMessageTimeToLive.Value);

                continue;
            }

            var topicBuilder = serviceBus
                .AddServiceBusTopic(CreateResourceName(serviceBus, TopicKind, topic.TopicName), topicName: topic.TopicName)
                .WithProperties(t => t.DefaultMessageTimeToLive = topic.DefaultMessageTimeToLive ?? TimeSpan.FromDays(1));

            annotation.AddTopic(topic.TopicName, topicBuilder, topic.DefaultMessageTimeToLive.HasValue);
        }

        foreach (var @event in subscriptions)
        {
            var subscriptionName = @event.SubscriptionName!;
            if (annotation.ContainsSubscription(@event.TopicName, subscriptionName))
                continue;

            annotation.TryGetTopic(@event.TopicName, out var topicBuilder);

            var subscriptionBuilder = topicBuilder
                .AddServiceBusSubscription(
                    CreateResourceName(serviceBus, SubscriptionKind, subscriptionName, topicBuilder.Resource.TopicName),
                    subscriptionName: subscriptionName)
                .WithProperties(s =>
                {
                    s.DeadLetteringOnMessageExpiration = @event.DeadLetterOnMessageExpiration ?? true;
                    s.DefaultMessageTimeToLive = @event.DefaultMessageTimeToLive ?? TimeSpan.FromDays(1);
                    s.LockDuration = TimeSpan.FromMinutes(5);
                    s.MaxDeliveryCount = 10;
                });

            annotation.AddSubscription(subscriptionBuilder);
        }

        return serviceBus;
    }

    private static string CreateResourceName(
        IResourceBuilder<AzureServiceBusResource> serviceBus,
        string kind,
        string entityName,
        string? topicName = null)
    {
        var takenNames = serviceBus.ApplicationBuilder.Resources
            .Select(resource => resource.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (IsValidResourceName(entityName) && !takenNames.Contains(entityName))
            return entityName;

        var uniquenessKey = $"{kind}|{topicName}|{entityName}";
        var sanitizedEntity = FitResourceName(SanitizeResourceName(entityName, kind), uniquenessKey);
        if (!takenNames.Contains(sanitizedEntity))
            return sanitizedEntity;

        var qualifiedBase = SanitizeResourceName(topicName is null ? $"{kind}-{entityName}" : $"{topicName}-{entityName}", kind);
        var qualifiedCandidate = FitResourceName(qualifiedBase, uniquenessKey);
        if (!takenNames.Contains(qualifiedCandidate))
            return qualifiedCandidate;

        var hashedCandidate = FitResourceName(qualifiedBase, uniquenessKey, alwaysAppendHash: true);
        if (!takenNames.Contains(hashedCandidate))
            return hashedCandidate;

        var counter = 2;
        while (true)
        {
            var suffix = $"-{counter}";
            var prefixLength = Math.Min(hashedCandidate.Length, MaxResourceNameLength - suffix.Length);
            var numberedCandidate = $"{hashedCandidate[..prefixLength].TrimEnd('-')}{suffix}";
            if (!takenNames.Contains(numberedCandidate))
                return numberedCandidate;

            counter++;
        }
    }

    private static string SanitizeResourceName(string value, string kind)
    {
        var builder = new StringBuilder(value.Length);

        foreach (var ch in value)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        if (builder.Length > 0 && builder[^1] == '-')
            builder.Length--;

        if (builder.Length == 0)
            return kind;

        return char.IsAsciiLetter(builder[0]) ? builder.ToString() : $"{kind}-{builder}";
    }

    private static string FitResourceName(string sanitizedName, string uniquenessKey, bool alwaysAppendHash = false)
    {
        if (sanitizedName.Length <= MaxResourceNameLength && !alwaysAppendHash)
            return sanitizedName;

        Span<byte> hashBytes = stackalloc byte[SHA256.HashSizeInBytes];
        ComputeUtf8Sha256(uniquenessKey, hashBytes);
        var hash = Convert.ToHexStringLower(hashBytes[..ResourceNameHashByteCount]);
        var prefixLength = Math.Min(sanitizedName.Length, MaxResourceNameLength - hash.Length - 1);

        return $"{sanitizedName.AsSpan(0, prefixLength).TrimEnd('-')}-{hash}";
    }

    private static void ComputeUtf8Sha256(string value, Span<byte> destination)
    {
        var maxByteCount = Encoding.UTF8.GetMaxByteCount(value.Length);

        if (maxByteCount <= 256)
        {
            Span<byte> stackBuffer = stackalloc byte[256];
            var written = Encoding.UTF8.GetBytes(value.AsSpan(), stackBuffer);
            SHA256.HashData(stackBuffer[..written], destination);
            return;
        }

        var rented = ArrayPool<byte>.Shared.Rent(maxByteCount);
        try
        {
            var written = Encoding.UTF8.GetBytes(value.AsSpan(), rented);
            SHA256.HashData(rented.AsSpan(0, written), destination);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool IsValidResourceName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > MaxResourceNameLength)
            return false;

        if (!char.IsAsciiLetter(name[0]) || name[^1] == '-')
            return false;

        var previousWasHyphen = false;

        foreach (var ch in name)
        {
            if (ch == '-')
            {
                if (previousWasHyphen)
                    return false;

                previousWasHyphen = true;
            }
            else if (char.IsAsciiLetterOrDigit(ch))
            {
                previousWasHyphen = false;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static FlowlyQueueAnnotation GetOrCreateAnnotation(IResourceBuilder<AzureServiceBusResource> serviceBus)
    {
        var annotation = serviceBus.Resource.Annotations
            .OfType<FlowlyQueueAnnotation>()
            .FirstOrDefault();

        if (annotation is not null)
            return annotation;

        annotation = new FlowlyQueueAnnotation();
        serviceBus.WithAnnotation(annotation);
        CapTimeToLiveOnEmulatorAtStart(serviceBus, annotation);
        ConfigureTargetedSubscriptionRules(serviceBus, annotation);

        return annotation;
    }

    private static void CapTimeToLiveOnEmulatorAtStart(IResourceBuilder<AzureServiceBusResource> serviceBus, FlowlyQueueAnnotation annotation)
        => serviceBus.ApplicationBuilder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
        {
            if (serviceBus.Resource.IsEmulator)
                annotation.CapTimeToLive(EmulatorMaxTimeToLive);

            return Task.CompletedTask;
        });

    private static void ConfigureTargetedSubscriptionRules(IResourceBuilder<AzureServiceBusResource> serviceBus, FlowlyQueueAnnotation annotation)
    {
        serviceBus.ApplicationBuilder
            .CreateResourceBuilder(new AzureServiceBusEmulatorResource(serviceBus.Resource))
            .WithConfiguration(config => AddTargetedFilterRulesToEmulatorConfig(config, annotation));

        serviceBus.ConfigureInfrastructure(infrastructure =>
        {
            if (!serviceBus.Resource.IsEmulator)
                AddTargetedFilterRulesToInfrastructure(infrastructure, annotation);
        });
    }

    private static void AddTargetedFilterRulesToEmulatorConfig(JsonNode config, FlowlyQueueAnnotation annotation)
    {
        if (config["UserConfig"]?["Namespaces"] is not JsonArray namespaces)
            return;

        foreach (var serviceBusNamespace in namespaces.OfType<JsonObject>())
        {
            if (serviceBusNamespace["Topics"] is not JsonArray topics)
                continue;

            foreach (var topic in topics.OfType<JsonObject>())
            {
                var topicName = (string?)topic["Name"];
                if (topicName is null || topic["Subscriptions"] is not JsonArray subscriptions)
                    continue;

                foreach (var subscription in subscriptions.OfType<JsonObject>())
                {
                    var subscriptionName = (string?)subscription["Name"];
                    if (subscriptionName is null || !annotation.ContainsSubscription(topicName, subscriptionName))
                        continue;

                    if (subscription["Rules"] is not JsonArray rules)
                    {
                        rules = [];
                        subscription["Rules"] = rules;
                    }

                    foreach (var existingRule in rules.OfType<JsonObject>()
                                 .Where(rule => string.Equals((string?)rule["Name"], DefaultRuleName, StringComparison.OrdinalIgnoreCase))
                                 .ToList())
                    {
                        rules.Remove(existingRule);
                    }

                    rules.Add(CreateEmulatorTargetedRule(subscriptionName));
                }
            }
        }
    }

    private static JsonNode CreateEmulatorTargetedRule(string subscriptionName)
        => new JsonObject
        {
            ["Name"] = DefaultRuleName,
            ["Properties"] = new JsonObject
            {
                ["FilterType"] = "Sql",
                ["SqlFilter"] = new JsonObject
                {
                    ["SqlExpression"] = BuildTargetedFilterExpression(subscriptionName)
                }
            }
        };

    private static void AddTargetedFilterRulesToInfrastructure(AzureResourceInfrastructure infrastructure, FlowlyQueueAnnotation annotation)
    {
        var provisionableResources = infrastructure.GetProvisionableResources().OfType<ProvisionableResource>().ToList();
        var existingRules = provisionableResources.OfType<ServiceBusRule>().ToList();
        var usedIdentifiers = provisionableResources.Select(resource => resource.BicepIdentifier).ToHashSet(StringComparer.Ordinal);

        foreach (var subscription in provisionableResources.OfType<ServiceBusSubscription>())
        {
            var subscriptionName = GetLiteralString(subscription.Name);
            var topicName = GetLiteralString(subscription.Parent?.Name);
            if (subscriptionName is null || topicName is null || !annotation.ContainsSubscription(topicName, subscriptionName))
                continue;

            var existingDefaultRule = existingRules.FirstOrDefault(rule =>
                ReferenceEquals(rule.Parent, subscription)
                && string.Equals(GetLiteralString(rule.Name), DefaultRuleName, StringComparison.OrdinalIgnoreCase));

            if (existingDefaultRule is not null)
            {
                existingDefaultRule.FilterType = ServiceBusFilterType.SqlFilter;
                existingDefaultRule.SqlFilter = new ServiceBusSqlFilter { SqlExpression = BuildTargetedFilterExpression(subscriptionName) };
                continue;
            }

            var ruleIdentifier = AllocateUniqueBicepIdentifier(
                Infrastructure.NormalizeBicepIdentifier($"{subscription.BicepIdentifier}_default_rule"),
                usedIdentifiers);

            infrastructure.Add(new ServiceBusRule(ruleIdentifier, ServiceBusRule.ResourceVersions.V2024_01_01)
            {
                Name = DefaultRuleName,
                Parent = subscription,
                FilterType = ServiceBusFilterType.SqlFilter,
                SqlFilter = new ServiceBusSqlFilter { SqlExpression = BuildTargetedFilterExpression(subscriptionName) }
            });
        }
    }

    private static string? GetLiteralString(BicepValue<string>? bicepValue)
        => bicepValue is IBicepValue { Kind: BicepValueKind.Literal } ? bicepValue.Value : null;

    private static string AllocateUniqueBicepIdentifier(string baseIdentifier, HashSet<string> usedIdentifiers)
    {
        if (usedIdentifiers.Add(baseIdentifier))
            return baseIdentifier;

        var suffix = 2;
        while (!usedIdentifiers.Add($"{baseIdentifier}_{suffix}"))
        {
            suffix++;
        }

        return $"{baseIdentifier}_{suffix}";
    }

    private static string BuildTargetedFilterExpression(string subscriptionName)
        => $"(NOT EXISTS([{FlowlyMessageProperties.TargetSubscription}])) OR [{FlowlyMessageProperties.TargetSubscription}] = '{subscriptionName}'";

    private static (IReadOnlyList<DeferredQueueRegistration> Queues, IReadOnlyList<DiscoveredTopic> Topics, IReadOnlyList<DeferredEventRegistration> Subscriptions) DiscoverFromAssembly(
        string assemblyPath,
        string? providerName)
    {
        var loadContext = new AssemblyLoadContext($"flowly-aspire-{Guid.NewGuid():N}", true);
        loadContext.Resolving += (_, name) =>
        {
            var path = Path.Combine(Path.GetDirectoryName(assemblyPath)!, $"{name.Name}.dll");
            return File.Exists(path) ? loadContext.LoadFromAssemblyPath(path) : null;
        };

        try
        {
            var assembly = loadContext.LoadFromAssemblyPath(assemblyPath);

            var configTypes = assembly.GetTypes()
                .Where(t => t is { IsClass: true, IsAbstract: false }
                            && typeof(FlowlyDesignTimeFactory).IsAssignableFrom(t)
                            && typeof(IFlowlyConfiguration).IsAssignableFrom(t))
                .ToList();

            if (configTypes.Count == 0)
                throw new InvalidOperationException(
                    $"No FlowlyDesignTimeFactory + IFlowlyConfiguration class found in '{Path.GetFileName(assemblyPath)}'. " +
                    $"Aspire topology discovery requires a class that inherits FlowlyDesignTimeFactory and implements IFlowlyConfiguration. " +
                    $"Inline AddFlowly() configurations are not supported — use the class-based pattern instead.");

            var manifests = configTypes.SelectMany(t => FlowlyDesignTimeFactory.DiscoverQueues(t)).ToList();
            var selectedManifests = SelectManifests(manifests, providerName);

            var queues = selectedManifests
                .SelectMany(m => m.Queues)
                .GroupBy(r => r.QueueName, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            var allEvents = selectedManifests
                .SelectMany(m => m.Events)
                .ToList();

            var topics = allEvents
                .GroupBy(e => e.TopicName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new DiscoveredTopic(
                    g.Key,
                    g.Select(e => e.DefaultMessageTimeToLive).FirstOrDefault(timeToLive => timeToLive.HasValue)))
                .ToList();

            var subscriptions = allEvents
                .Where(e => e.SubscriptionName is not null)
                .GroupBy(e => (e.TopicName, e.SubscriptionName!), TopicSubscriptionComparer.Instance)
                .Select(g => g.First())
                .ToList();

            return (queues, topics, subscriptions);
        }
        finally
        {
            loadContext.Unload();
        }
    }

    private static IReadOnlyList<ProviderQueueManifest> SelectManifests(IReadOnlyList<ProviderQueueManifest> manifests, string? providerName)
    {
        if (providerName is not null)
        {
            var matched = manifests
                .Where(m => string.Equals(m.ProviderName, providerName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matched.Count == 0)
            {
                var available = string.Join(", ", manifests.Select(m => m.ProviderName));
                throw new InvalidOperationException(
                    $"No provider named '{providerName}' was found. Available providers: {available}");
            }

            return matched;
        }

        var azurePrimary = manifests
            .Where(m => m.IsPrimary && string.Equals(m.TransportType, AzureServiceBusTransportType, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (azurePrimary.Count > 0)
            return azurePrimary;

        var anyAzure = manifests
            .Where(m => string.Equals(m.TransportType, AzureServiceBusTransportType, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (anyAzure.Count > 0)
            return anyAzure;

        var primaryManifests = manifests.Where(m => m.IsPrimary).ToList();
        return primaryManifests.Count > 0 ? primaryManifests : manifests;
    }

    private static string FindAssemblyPath(string projectPath)
    {
        var projectDir = Path.GetDirectoryName(projectPath)
                         ?? throw new InvalidOperationException($"Cannot determine directory for project: {projectPath}");

        var assemblyName = Path.GetFileNameWithoutExtension(projectPath);
        var binDir = Path.Combine(projectDir, "bin");

        if (!Directory.Exists(binDir))
            throw new InvalidOperationException(
                $"No build output found for '{assemblyName}'. Build the project before starting the AppHost.");

        var dll = Directory.GetFiles(binDir, $"{assemblyName}.dll", SearchOption.AllDirectories)
                      .OrderByDescending(File.GetLastWriteTime)
                      .FirstOrDefault()
                  ?? throw new InvalidOperationException(
                      $"Assembly '{assemblyName}.dll' not found under '{binDir}'. Build the project before starting the AppHost.");

        return dll;
    }

    private sealed record DiscoveredTopic(string TopicName, TimeSpan? DefaultMessageTimeToLive);

    private sealed class TopicSubscriptionComparer : IEqualityComparer<(string Topic, string Subscription)>
    {
        public static readonly TopicSubscriptionComparer Instance = new();

        public bool Equals((string Topic, string Subscription) x, (string Topic, string Subscription) y)
            => string.Equals(x.Topic, y.Topic, StringComparison.OrdinalIgnoreCase)
               && string.Equals(x.Subscription, y.Subscription, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Topic, string Subscription) obj)
            => HashCode.Combine(
                obj.Topic.ToLowerInvariant(),
                obj.Subscription.ToLowerInvariant());
    }
}

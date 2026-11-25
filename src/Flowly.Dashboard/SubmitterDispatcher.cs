using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Flowly.Jobs;
using Flowly.MessageInfrastructure.Registration;
using Flowly.MessageInfrastructure.SendSteps;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Dashboard;

/// <summary>
///     Builds the submitter lookup table from <see cref="FlowlySubmitterManifest" /> and
///     dispatches runtime submit requests to <see cref="IMessageSender" />, <see cref="IEventSender" />,
///     <see cref="IMessageCaller" /> or <see cref="IJobMessageSender" />.
/// </summary>
public sealed class SubmitterDispatcher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private readonly IReadOnlyList<SubmitterInfo> _submitters;

    /// <summary>
    ///     Initialises the dispatcher and generates a JSON schema for each registered submitter type, except
    ///     <see cref="SubmitterKind.Stream" /> submitters and Flowly's internal messages, which the dashboard does not offer.
    /// </summary>
    /// <param name="manifest">The submitter manifest populated during application configuration.</param>
    public SubmitterDispatcher(FlowlySubmitterManifest manifest)
    {
        var exporterOptions = new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true };

        _submitters = manifest.Submitters
            .Where(IsOffered)
            .Select(r =>
            {
                var schema = JsonOptions.GetJsonSchemaAsNode(r.MessageType, exporterOptions);
                return new SubmitterInfo(r.MessageType, r.MessageType.Name, r.QueueOrTopicName, r.Kind, schema.ToString());
            })
            .ToList();
    }

    /// <summary>
    ///     All submittable message types with their resolved metadata and JSON schema. Message stream submitters
    ///     (<see cref="SubmitterKind.Stream" />, registered with <c>AddMessageRecorder&lt;T&gt;</c>) and Flowly's internal
    ///     messages are not included.
    /// </summary>
    public IReadOnlyList<SubmitterInfo> Submitters => _submitters;

    internal static bool IsOffered(DeferredSubmitterRegistration deferredSubmitterRegistration)
        => deferredSubmitterRegistration.Kind is not SubmitterKind.Stream && !typeof(IFlowlySystemMessage).IsAssignableFrom(deferredSubmitterRegistration.MessageType);

    /// <summary>
    ///     Deserialises the payload and dispatches the message to the appropriate sender. An exception thrown by the sender
    ///     reaches the caller unchanged.
    /// </summary>
    /// <param name="typeName">The simple type name of the message (e.g. <c>OrderPlaced</c>).</param>
    /// <param name="payload">The raw JSON payload to deserialise.</param>
    /// <param name="serviceProvider">The DI scope to resolve senders from.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    ///     A JSON response string for <see cref="SubmitterKind.Call" /> submitters (the return value) or
    ///     <see cref="SubmitterKind.Job" /> submitters (the <see cref="Flowly.Jobs.Model.JobId" />);
    ///     <see langword="null" /> for fire-and-forget kinds.
    /// </returns>
    /// <exception cref="KeyNotFoundException">
    ///     No message, event, call or job submitter is registered for <paramref name="typeName" />; a
    ///     <see cref="SubmitterKind.Stream" /> submitter or an internal Flowly message does not count.
    /// </exception>
    /// <exception cref="JsonException"><paramref name="payload" /> is not valid JSON or does not fit the message type.</exception>
    /// <exception cref="InvalidOperationException">
    ///     <paramref name="payload" /> deserialises to <see langword="null" />, or a <see cref="SubmitterKind.Call" /> message
    ///     type does not implement <see cref="IReturns{TReturn}" />.
    /// </exception>
    public async Task<string?> Dispatch(
        string typeName,
        string payload,
        IServiceProvider serviceProvider,
        CancellationToken cancellationToken)
    {
        var info = _submitters.FirstOrDefault(s => s.TypeName == typeName)
            ?? throw new KeyNotFoundException($"No submitter registered for type '{typeName}'.");

        var message = JsonSerializer.Deserialize(payload, info.MessageType, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialise payload for '{typeName}'.");

        SubmitMethod submit = info.Kind switch
        {
            SubmitterKind.Message => CloseOver(SendMessage<object>, info.MessageType),
            SubmitterKind.Event   => CloseOver(RaiseEvent<object>, info.MessageType),
            SubmitterKind.Call    => CloseOver(Call<IReturns<object>, object>, info.MessageType, GetReturnType(info.MessageType)),
            SubmitterKind.Job     => CloseOver(QueueJob<IJobMessage>, info.MessageType),
            _                     => throw new InvalidOperationException($"Unknown submitter kind '{info.Kind}'.")
        };

        return await submit(message, serviceProvider, cancellationToken);
    }

    private static async Task<string?> SendMessage<TMessage>(object message, IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await serviceProvider.GetRequiredService<IMessageSender>().Send((TMessage)message, cancellationToken);
        return null;
    }

    private static async Task<string?> RaiseEvent<TEvent>(object message, IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await serviceProvider.GetRequiredService<IEventSender>().RaiseEvent((TEvent)message, cancellationToken);
        return null;
    }

    private static async Task<string?> Call<TMessage, TReturn>(object message, IServiceProvider serviceProvider, CancellationToken cancellationToken)
        where TMessage : class, IReturns<TReturn>
        where TReturn : class
        => SerializeResult(await serviceProvider.GetRequiredService<IMessageCaller>().Call<TMessage, TReturn>((TMessage)message, cancellationToken));

    private static async Task<string?> QueueJob<TMessage>(object message, IServiceProvider serviceProvider, CancellationToken cancellationToken)
        where TMessage : IJobMessage
        => SerializeResult(await serviceProvider.GetRequiredService<IJobMessageSender>().QueueJob((TMessage)message, cancellationToken));

    private static string? SerializeResult(object? result) => result is null ? null : JsonSerializer.Serialize(result, JsonOptions);

    /// <summary>
    ///     Rebinds a generic submit method to type arguments only known at runtime. The method is passed as a delegate closed
    ///     over placeholder types rather than looked up by name, so the compiler checks its signature and the sender call
    ///     inside it, and invoking the returned delegate does not wrap exceptions.
    /// </summary>
    private static SubmitMethod CloseOver(SubmitMethod submitMethod, params Type[] typeArguments)
        => submitMethod.Method.GetGenericMethodDefinition().MakeGenericMethod(typeArguments).CreateDelegate<SubmitMethod>();

    private static Type GetReturnType(Type messageType)
    {
        var iReturns = messageType.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReturns<>));

        return iReturns?.GetGenericArguments()[0]
            ?? throw new InvalidOperationException(
                $"Call message type '{messageType.Name}' does not implement IReturns<TReturn>.");
    }

    private delegate Task<string?> SubmitMethod(object message, IServiceProvider serviceProvider, CancellationToken cancellationToken);
}

/// <summary>
///     Describes a single submittable message type exposed by the dashboard.
/// </summary>
/// <param name="MessageType">The CLR type of the message.</param>
/// <param name="TypeName">The simple name used to identify this submitter in API calls.</param>
/// <param name="QueueOrTopicName">The resolved queue or topic name.</param>
/// <param name="Kind">The kind of submitter.</param>
/// <param name="JsonSchema">The JSON Schema string describing the message payload structure.</param>
public record SubmitterInfo(
    Type MessageType,
    string TypeName,
    string QueueOrTopicName,
    SubmitterKind Kind,
    string JsonSchema);

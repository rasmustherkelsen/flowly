namespace Flowly.MessageInfrastructure.Telemetry;

/// <summary>
///     Opt-in interface that a message, event, call or job contract can implement to attach custom OpenTelemetry span tags.
///     Flowly automatically calls <see cref="GetOpenTelemetryTags" /> and sets the returned key-value pairs on
///     the active <see cref="System.Diagnostics.Activity" /> whenever a producer span (<c>flowly.send</c>, which
///     includes queued jobs, <c>flowly.event.raise</c> or <c>flowly.call</c>) or a consumer span
///     (<c>flowly.handle</c> / <c>flowly.event.handle</c>) is started for that message type. Batch and stream
///     handlers are the exception: their consumer span gets no custom tags.
/// </summary>
/// <remarks>
///     Tags appear on the span in Jaeger (and any OTel-compatible backend) and can be used to filter and
///     correlate traces by business-level values such as order IDs, customer IDs, or tenant identifiers.
///     Avoid returning high-cardinality values as metric dimensions — tags are traces-only.
///     The method runs only when the span is started. An exception it throws marks that span as failed: on the sending side nothing is
///     sent and the exception reaches the caller; on the receiving side it escapes before the handler runs, and Flowly neither
///     completes nor dead-letters the message.
/// </remarks>
/// <example>
///     <code>
///     public record SubmitOrderMessage(string OrderId, string CustomerId) : IOpenTelemetryTagsProvider
///     {
///         public IEnumerable&lt;KeyValuePair&lt;string, object?&gt;&gt; GetOpenTelemetryTags() =>
///         [
///             new("order.id", OrderId),
///             new("customer.id", CustomerId),
///         ];
///     }
///     </code>
/// </example>
public interface IOpenTelemetryTagsProvider
{
    /// <summary>
    ///     Returns the key-value pairs to attach as tags on the OpenTelemetry span for this message.
    /// </summary>
    /// <returns>
    ///     A sequence of <see cref="KeyValuePair{TKey,TValue}" /> where the key is the tag name and the value
    ///     is the tag value (any scalar type accepted by
    ///     <see cref="System.Diagnostics.Activity.SetTag(string, object?)" />).
    /// </returns>
    IEnumerable<KeyValuePair<string, object?>> GetOpenTelemetryTags();
}

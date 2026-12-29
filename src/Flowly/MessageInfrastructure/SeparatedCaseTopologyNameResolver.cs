using System.Collections.Concurrent;
using System.Reflection;

namespace Flowly.MessageInfrastructure;

/// <summary>
///     Base class for <see cref="ITopologyNameResolver" /> implementations that derive broker names from .NET type names
///     by converting PascalCase to a lowercase separated form. The word separator (e.g. <c>-</c> for kebab-case or
///     <c>.</c> for dot-case) is supplied by the subclass constructor. Attribute overrides via
///     <see cref="QueueNameAttribute" /> and <see cref="EventNameAttribute" /> are always respected.
/// </summary>
public abstract class SeparatedCaseTopologyNameResolver : ITopologyNameResolver
{
    private const string ReplySegment = "reply";

    private readonly string _separator;

    private readonly ConcurrentDictionary<Type, string> _queueNameCache = new();

    private readonly ConcurrentDictionary<Type, string> _eventNameCache = new();

    private readonly ConcurrentDictionary<Type, string> _subscriptionNameCache = new();

    /// <summary>
    ///     Initialises the resolver with the given word separator.
    /// </summary>
    /// <param name="separator">
    ///     The string inserted between words when converting PascalCase type names to lowercase separated form
    ///     (e.g. <c>"-"</c> produces kebab-case, <c>"."</c> produces dot-case).
    /// </param>
    protected SeparatedCaseTopologyNameResolver(string separator) => _separator = separator;

    /// <summary>
    ///     Resolves the queue name for <typeparamref name="TMessage" />. Returns the value of
    ///     <see cref="QueueNameAttribute" /> if present on the type; otherwise derives a separated-case name from the type
    ///     name with any trailing <c>Message</c> suffix stripped (e.g. <c>ProcessOrderMessage</c> with separator <c>-</c>
    ///     → <c>process-order</c>; with separator <c>.</c> → <c>process.order</c>).
    /// </summary>
    /// <typeparam name="TMessage">The message contract type to resolve a queue name for.</typeparam>
    /// <returns>The resolved queue name in lowercase separated form.</returns>
    public string ResolveQueueName<TMessage>()
        => _queueNameCache.GetOrAdd(
            typeof(TMessage),
            static (type, resolver) => type.GetCustomAttribute<QueueNameAttribute>()?.QueueName ?? resolver.DeriveName(type.Name, "Message"),
            this);

    /// <summary>
    ///     Resolves the topic or exchange name for <typeparamref name="TEvent" />. Returns the value of
    ///     <see cref="EventNameAttribute" /> if present on the type; otherwise derives a separated-case name from the type
    ///     name with any trailing <c>Event</c> suffix stripped (e.g. <c>OrderPlacedEvent</c> with separator <c>-</c>
    ///     → <c>order-placed</c>; with separator <c>.</c> → <c>order.placed</c>).
    /// </summary>
    /// <typeparam name="TEvent">The event contract type to resolve a topic or exchange name for.</typeparam>
    /// <returns>The resolved topic or exchange name in lowercase separated form.</returns>
    public string ResolveEventName<TEvent>()
        => _eventNameCache.GetOrAdd(
            typeof(TEvent),
            static (type, resolver) => type.GetCustomAttribute<EventNameAttribute>()?.Name ?? resolver.DeriveName(type.Name, "Event"),
            this);

    /// <summary>
    ///     Resolves the subscription name for <typeparamref name="THandler" />. Derives a separated-case name directly from
    ///     the handler type name without stripping any suffix (e.g. <c>EmailNotificationHandler</c> with separator <c>-</c>
    ///     → <c>email-notification-handler</c>; with separator <c>.</c> → <c>email.notification.handler</c>).
    /// </summary>
    /// <typeparam name="THandler">The event handler type to resolve a subscription name for.</typeparam>
    /// <returns>The resolved subscription name in lowercase separated form.</returns>
    public string ResolveSubscriptionName<THandler>()
        => _subscriptionNameCache.GetOrAdd(
            typeof(THandler),
            static (type, resolver) => resolver.ToSeparatedCase(type.Name, type.Name.Length),
            this);

    /// <inheritdoc />
    public string ResolveReplyQueueName(string callQueueName, string instanceName)
    {
        var normalizedLength = 0;

        for (var i = 0; i < instanceName.Length; i++)
        {
            var lowered = char.ToLowerInvariant(instanceName[i]);
            normalizedLength += IsAllowedInstanceChar(lowered, _separator) ? 1 : _separator.Length;
        }

        var totalLength = callQueueName.Length + _separator.Length + ReplySegment.Length + _separator.Length + normalizedLength;

        return string.Create(totalLength, (callQueueName, instanceName, _separator), static (destination, state) =>
        {
            var (queueName, instance, separator) = state;
            var position = 0;

            queueName.AsSpan().CopyTo(destination[position..]);
            position += queueName.Length;

            separator.AsSpan().CopyTo(destination[position..]);
            position += separator.Length;

            ReplySegment.AsSpan().CopyTo(destination[position..]);
            position += ReplySegment.Length;

            separator.AsSpan().CopyTo(destination[position..]);
            position += separator.Length;

            for (var i = 0; i < instance.Length; i++)
            {
                var lowered = char.ToLowerInvariant(instance[i]);
                if (IsAllowedInstanceChar(lowered, separator))
                {
                    destination[position++] = lowered;
                }
                else
                {
                    separator.AsSpan().CopyTo(destination[position..]);
                    position += separator.Length;
                }
            }
        });
    }

    private string DeriveName(string typeName, string suffix)
    {
        var length = typeName.EndsWith(suffix, StringComparison.Ordinal)
            ? typeName.Length - suffix.Length
            : typeName.Length;

        return ToSeparatedCase(typeName, length);
    }

    private string ToSeparatedCase(string source, int length)
    {
        if (length == 0)
        {
            return string.Empty;
        }

        var boundaryCount = 0;
        for (var i = 1; i < length; i++)
        {
            if (char.IsAsciiLetterLower(source[i - 1]) && char.IsAsciiLetterUpper(source[i]))
            {
                boundaryCount++;
            }
        }

        var totalLength = length + (boundaryCount * _separator.Length);

        return string.Create(totalLength, (source, length, _separator), static (destination, state) =>
        {
            var (text, textLength, separator) = state;
            var position = 0;

            destination[position++] = char.ToLowerInvariant(text[0]);

            for (var i = 1; i < textLength; i++)
            {
                if (char.IsAsciiLetterLower(text[i - 1]) && char.IsAsciiLetterUpper(text[i]))
                {
                    separator.AsSpan().CopyTo(destination[position..]);
                    position += separator.Length;
                }

                destination[position++] = char.ToLowerInvariant(text[i]);
            }
        });
    }

    private static bool IsAllowedInstanceChar(char lowered, string separator)
        => char.IsAsciiLetterLower(lowered) || char.IsAsciiDigit(lowered) || separator.Contains(lowered);
}
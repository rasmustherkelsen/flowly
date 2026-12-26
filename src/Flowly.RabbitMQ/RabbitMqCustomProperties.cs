using Flowly.Transport;

namespace Flowly.RabbitMQ;

internal static class RabbitMqCustomProperties
{
    private const string FirstDeathPrefix = "x-first-death-";
    private const string LastDeathPrefix = "x-last-death-";

    public static IReadOnlyDictionary<string, string> Read(IDictionary<string, object?>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return CustomMessageProperties.Empty;
        }

        if (headers is Dictionary<string, object?> dictionary)
        {
            return ReadDictionary(dictionary);
        }

        Dictionary<string, string>? customProperties = null;

        foreach (var (key, value) in headers)
        {
            if (IsBrokerDeathHeader(key) || CustomMessageProperties.IsReserved(key) || CustomMessageProperties.ToText(value) is not { } text)
            {
                continue;
            }

            customProperties ??= new Dictionary<string, string>();
            customProperties[key] = text;
        }

        return customProperties ?? CustomMessageProperties.Empty;
    }

    private static IReadOnlyDictionary<string, string> ReadDictionary(Dictionary<string, object?> headers)
    {
        Dictionary<string, string>? customProperties = null;

        foreach (var (key, value) in headers)
        {
            if (IsBrokerDeathHeader(key) || CustomMessageProperties.IsReserved(key) || CustomMessageProperties.ToText(value) is not { } text)
            {
                continue;
            }

            customProperties ??= new Dictionary<string, string>();
            customProperties[key] = text;
        }

        return customProperties ?? CustomMessageProperties.Empty;
    }

    private static bool IsBrokerDeathHeader(string key)
        => key.StartsWith(FirstDeathPrefix, StringComparison.Ordinal) || key.StartsWith(LastDeathPrefix, StringComparison.Ordinal);
}

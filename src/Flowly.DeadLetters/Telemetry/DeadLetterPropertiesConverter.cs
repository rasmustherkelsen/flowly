using System.Diagnostics;
using System.Text.Json;

namespace Flowly.DeadLetters.Telemetry;

internal static class DeadLetterPropertiesConverter
{
    public static ActivityContext ParseActivityContext(string messagePropertiesJson)
    {
        using var document = JsonDocument.Parse(messagePropertiesJson);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        if (!document.RootElement.TryGetProperty("traceparent", out var traceparentElement)
            || traceparentElement.ValueKind != JsonValueKind.String)
        {
            return default;
        }

        var traceparent = traceparentElement.GetString();
        if (traceparent is null)
        {
            return default;
        }

        var tracestate = document.RootElement.TryGetProperty("tracestate", out var tracestateElement)
                         && tracestateElement.ValueKind == JsonValueKind.String
            ? tracestateElement.GetString()
            : null;

        return ActivityContext.TryParse(traceparent, tracestate, isRemote: true, out var context) ? context : default;
    }

    public static ActivityContext ParseActivityContext(Dictionary<string, object> applicationProperties)
    {
        if (!applicationProperties.TryGetValue("traceparent", out var raw) || raw is not string traceparent)
            return default;

        var tracestate = applicationProperties.TryGetValue("tracestate", out var tsRaw) && tsRaw is string ts ? ts : null;

        return ActivityContext.TryParse(traceparent, tracestate, isRemote: true, out var context) ? context : default;
    }

    public static Dictionary<string, object> DeserializeProperties(string messagePropertiesJson)
    {
        using var document = JsonDocument.Parse(messagePropertiesJson);

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return new Dictionary<string, object>();
        }

        var converted = new Dictionary<string, object>();

        foreach (var property in document.RootElement.EnumerateObject())
        {
            converted[property.Name] = property.Value.ValueKind == JsonValueKind.Null
                ? null!
                : ConvertJsonElement(property.Value);
        }

        return converted;
    }

    public static Dictionary<string, object> ConvertProperties(Dictionary<string, object> rawProperties)
    {
        var converted = new Dictionary<string, object>(rawProperties.Count);

        foreach (var (key, value) in rawProperties)
        {
            converted[key] = ConvertPropertyValue(value);
        }

        return converted;
    }

    private static object ConvertPropertyValue(object value)
        => value is JsonElement element ? ConvertJsonElement(element) : value;

    private static object ConvertJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.Number when element.TryGetInt32(out var i) => i,
        JsonValueKind.Number when element.TryGetInt64(out var l) => l,
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => element.ToString()
    };
}

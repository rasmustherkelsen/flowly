namespace Flowly.Transport;

internal static class StartBeforeProperty
{
    public static long ToValue(DateTimeOffset startBefore) => startBefore.ToUnixTimeMilliseconds();

    public static DateTimeOffset? Read(object? value)
        => value switch
        {
            long l => DateTimeOffset.FromUnixTimeMilliseconds(l),
            int i => DateTimeOffset.FromUnixTimeMilliseconds(i),
            byte[] b when Utf8HeaderParser.TryParseInt64(b, out var parsed) => DateTimeOffset.FromUnixTimeMilliseconds(parsed),
            string s when long.TryParse(s, out var parsed) => DateTimeOffset.FromUnixTimeMilliseconds(parsed),
            _ => null
        };
}

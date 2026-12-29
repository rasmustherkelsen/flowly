using System.Buffers.Text;

namespace Flowly.Transport;

internal static class Utf8HeaderParser
{
    public static bool TryParseInt32(ReadOnlySpan<byte> utf8Bytes, out int value)
    {
        var trimmed = TrimAsciiWhitespace(utf8Bytes);

        return Utf8Parser.TryParse(trimmed, out value, out var bytesConsumed) && bytesConsumed == trimmed.Length;
    }

    public static bool TryParseInt64(ReadOnlySpan<byte> utf8Bytes, out long value)
    {
        var trimmed = TrimAsciiWhitespace(utf8Bytes);

        return Utf8Parser.TryParse(trimmed, out value, out var bytesConsumed) && bytesConsumed == trimmed.Length;
    }

    private static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> utf8Bytes)
    {
        var start = 0;
        while (start < utf8Bytes.Length && IsAsciiWhitespace(utf8Bytes[start]))
        {
            start++;
        }

        var end = utf8Bytes.Length;
        while (end > start && IsAsciiWhitespace(utf8Bytes[end - 1]))
        {
            end--;
        }

        return utf8Bytes.Slice(start, end - start);
    }

    private static bool IsAsciiWhitespace(byte value)
        => value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';
}

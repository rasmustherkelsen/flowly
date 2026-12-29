using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Flowly.DeadLetters.Services;

internal static class ReplacementMessageBodyValidator
{
    private const int StackAllocByteThreshold = 1024;

    internal const int MaxBytes = 256 * 1024;

    internal static void Validate(string storedMessageBody, string replacementMessageBody)
    {
        if (string.IsNullOrWhiteSpace(replacementMessageBody))
        {
            throw new InvalidReplacementMessageBodyException("The replacement message body must not be empty.");
        }

        var replacementByteCount = Encoding.UTF8.GetByteCount(replacementMessageBody);
        if (replacementByteCount > MaxBytes)
        {
            throw new InvalidReplacementMessageBodyException($"The replacement message body must not be larger than {MaxBytes} bytes (256 KiB) as UTF-8.");
        }

        if (IsJson(storedMessageBody) && !IsJson(replacementMessageBody, replacementByteCount))
        {
            throw new InvalidReplacementMessageBodyException("The stored message body is JSON, so the replacement message body must be valid JSON too.");
        }
    }

    private static bool IsJson(string body) => IsJson(body, Encoding.UTF8.GetByteCount(body));

    private static bool IsJson(string body, int exactByteCount)
    {
        if (exactByteCount == 0)
        {
            return false;
        }

        if (exactByteCount <= StackAllocByteThreshold)
        {
            Span<byte> stackBuffer = stackalloc byte[StackAllocByteThreshold];
            var written = Encoding.UTF8.GetBytes(body.AsSpan(), stackBuffer);
            return IsValidJson(stackBuffer[..written]);
        }

        var rented = ArrayPool<byte>.Shared.Rent(exactByteCount);
        try
        {
            var written = Encoding.UTF8.GetBytes(body.AsSpan(), rented);
            return IsValidJson(rented.AsSpan(0, written));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool IsValidJson(ReadOnlySpan<byte> utf8Json)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8Json, isFinalBlock: true, state: default);

            if (!reader.Read())
            {
                return false;
            }

            reader.Skip();
            return !reader.Read();
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

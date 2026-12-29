using System.Text;
using Flowly.Transport;

namespace Flowly.Tests.Transport;

public class Utf8HeaderParserTests
{
    public class TryParseInt32
    {
        [Theory]
        [InlineData("0", 0)]
        [InlineData("42", 42)]
        [InlineData("-7", -7)]
        [InlineData("  123 \t\r\n", 123)]
        public void WithValidUtf8Integer_ReturnsTrueAndValue(string raw, int expected)
        {
            var result = Utf8HeaderParser.TryParseInt32(Encoding.UTF8.GetBytes(raw), out var value);

            Assert.True(result);
            Assert.Equal(expected, value);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("abc")]
        [InlineData("12abc")]
        [InlineData("9999999999999")]
        public void WithInvalidUtf8Integer_ReturnsFalse(string raw)
        {
            var result = Utf8HeaderParser.TryParseInt32(Encoding.UTF8.GetBytes(raw), out _);

            Assert.False(result);
        }
    }

    public class TryParseInt64
    {
        [Theory]
        [InlineData("0", 0L)]
        [InlineData("1735787045000", 1735787045000L)]
        [InlineData("-9876543210", -9876543210L)]
        [InlineData(" 9999999999 ", 9999999999L)]
        public void WithValidUtf8Long_ReturnsTrueAndValue(string raw, long expected)
        {
            var result = Utf8HeaderParser.TryParseInt64(Encoding.UTF8.GetBytes(raw), out var value);

            Assert.True(result);
            Assert.Equal(expected, value);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not-a-number")]
        [InlineData("42 trailing")]
        public void WithInvalidUtf8Long_ReturnsFalse(string raw)
        {
            var result = Utf8HeaderParser.TryParseInt64(Encoding.UTF8.GetBytes(raw), out _);

            Assert.False(result);
        }
    }
}

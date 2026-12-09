using System;
using JetBrains.Annotations;
using Xunit;
using Vestigium.Logging;

namespace Vestigium.Logging.Tests
{
    [TestSubject(typeof(LogId))]
    public class LogIdTest
    {
        [Theory]
        [InlineData("ValidId123", "ValidId123")] // Valid case
        [InlineData("abcd", "abcd")] // Minimum letters boundary
        [InlineData("a b c d", "a b c d")] // Spaces allowed
        [InlineData("1234abcd", "1234abcd")] // Numbers and letters
        public void Validate_ValidInputs_ReturnsId(string input, string expected)
        {
            var result = LogId.Validate(input, nameof(input));
            Assert.Equal(expected, result);
        }

        [Fact]
        public void Validate_Null_ThrowsArgumentNullException()
        {
            var exception = Assert.Throws<ArgumentNullException>(() => LogId.Validate(null, nameof(LogId)));
            Assert.Equal("id", exception.ParamName);
        }

        [Theory]
        [InlineData("")] // Empty string
        [InlineData("   ")] // Whitespace only
        public void Validate_EmptyOrWhiteSpace_ThrowsArgumentException(string input)
        {
            var exception = Assert.Throws<ArgumentException>(() => LogId.Validate(input, nameof(input)));
            Assert.Equal(nameof(input), exception.ParamName);
        }

        [Theory]
        [InlineData("abc")] // Less than minimum letters
        [InlineData("123")] // No letters
        [InlineData("a.b/c:d*e?f\"g<h>i|j")] // Contains reserved characters
        [InlineData("....")] // Only reserved characters
        public void Validate_InvalidInputs_ThrowsArgumentException(string input)
        {
            var exception = Assert.Throws<ArgumentException>(() => LogId.Validate(input, nameof(input)));
            Assert.Equal(nameof(input), exception.ParamName);
        }

        [Fact]
        public void Validate_ReservedCharacters_ThrowsArgumentException()
        {
            var reservedChars = new[] { '.', '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
            foreach (var reservedChar in reservedChars)
            {
                var input = $"Valid{reservedChar}Id";
                var exception = Assert.Throws<ArgumentException>(() => LogId.Validate(input, nameof(input)));
                Assert.Equal(nameof(input), exception.ParamName);
            }
        }
    }
}

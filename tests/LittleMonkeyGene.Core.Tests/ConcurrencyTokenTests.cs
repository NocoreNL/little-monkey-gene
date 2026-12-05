using System.Buffers.Text;
using System.Text;

namespace LittleMonkeyGene.Core.Tests;

public class ConcurrencyTokenTests
{
    [Theory]
    [InlineData("guid")]
    [InlineData("long")]
    [InlineData("bytes")]
    [InlineData("null")]
    public void Round_trips_through_its_string(string kind)
    {
        object? value = kind switch
        {
            "guid" => Guid.Parse("8f2b6c1e-0a4d-4c5e-9b7a-1d2e3f405162"),
            "long" => 1234567890123L,
            "bytes" => new byte[] { 0, 1, 254, 255 },
            _ => null,
        };
        var token = ConcurrencyToken.From([value]);

        var parsed = ConcurrencyToken.Parse(token.ToString());

        parsed.Should().Be(token);
        parsed.ToString().Should().Be(token.ToString());
    }

    [Fact]
    public void Equal_values_give_equal_tokens()
    {
        var first = ConcurrencyToken.From([new byte[] { 1, 2 }, 7L]);
        var second = ConcurrencyToken.From([new byte[] { 1, 2 }, 7L]);

        first.Should().Be(second);
        first.GetHashCode().Should().Be(second.GetHashCode());
        ConcurrencyToken.From([8L]).Should().NotBe(ConcurrencyToken.From([7L]));
    }

    [Fact]
    public void Parse_rejects_garbage()
    {
        var parse = () => ConcurrencyToken.Parse("%%");

        parse.Should().Throw<FormatException>();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[1]")]
    [InlineData("[[]]")]
    [InlineData("[\"a\"]x")]
    [InlineData("[\"a\"")]
    [InlineData("[\"a\"][]")]
    public void Base64url_of_another_shape_is_not_a_token(string json)
    {
        var value = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

        var parse = () => ConcurrencyToken.Parse(value);

        parse.Should().Throw<FormatException>();
        ConcurrencyToken.TryParse(value, out var token).Should().BeFalse();
        token.Should().BeNull();
    }

    [Fact]
    public void TryParse_of_null_is_false()
    {
        ConcurrencyToken.TryParse(null, out var token).Should().BeFalse();
        token.Should().BeNull();
    }
}

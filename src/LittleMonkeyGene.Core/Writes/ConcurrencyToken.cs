using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace LittleMonkeyGene;

/// <summary>
/// The values of an entity's concurrency tokens as they were read, in an opaque string form a client can keep and
/// send back with a change, so that the change is refused when someone else changed the entity in between.
/// </summary>
/// <remarks>
/// The string is the base64url form of a JSON array that holds each value as an invariant string. Two tokens are
/// equal when their strings are equal.
/// </remarks>
public sealed class ConcurrencyToken : IEquatable<ConcurrencyToken>
{
    private readonly string _encoded;

    private ConcurrencyToken(string encoded) => _encoded = encoded;

    /// <summary>
    /// Reads a token from its string form.
    /// </summary>
    /// <param name="value">The string, as <see cref="ToString"/> gave it.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException"><paramref name="value"/> is not the string form of a token.</exception>
    public static ConcurrencyToken Parse(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return TryParse(value, out var token)
            ? token
            : throw new FormatException("The value is not a concurrency token.");
    }

    /// <summary>
    /// Reads a token from its string form, without throwing on a malformed value.
    /// </summary>
    /// <param name="value">The string, as <see cref="ToString"/> gave it.</param>
    /// <param name="token">The token, when the value is well formed.</param>
    /// <returns><see langword="true"/> when the value is the string form of a token.</returns>
    public static bool TryParse([NotNullWhen(true)] string? value, [NotNullWhen(true)] out ConcurrencyToken? token)
    {
        token = null;
        if (value is null || WellFormed(value) is not { } json)
        {
            return false;
        }

        // Encoded again, so that a value with other padding bits reads as the token it stands for.
        token = new ConcurrencyToken(Base64Url.EncodeToString(json));
        return true;
    }

    /// <summary>
    /// Gives the stable string form of the token, which <see cref="Parse"/> reads back.
    /// </summary>
    /// <returns>The token as a base64url string.</returns>
    public override string ToString() => _encoded;

    /// <inheritdoc/>
    public bool Equals(ConcurrencyToken? other)
        => other is not null && string.Equals(_encoded, other._encoded, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as ConcurrencyToken);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_encoded);

    /// <summary>
    /// Makes the token of the given token values.
    /// </summary>
    /// <param name="values">The values of the entity's concurrency tokens, in model order.</param>
    /// <returns>The token.</returns>
    internal static ConcurrencyToken From(IReadOnlyList<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var value in values)
            {
                if (Format(value) is { } text)
                {
                    writer.WriteStringValue(text);
                }
                else
                {
                    writer.WriteNullValue();
                }
            }

            writer.WriteEndArray();
        }

        return new ConcurrencyToken(Base64Url.EncodeToString(buffer.WrittenSpan));
    }

    private static string? Format(object? value) => value switch
    {
        null => null,
        string text => text,
        byte[] bytes => Convert.ToBase64String(bytes),
        DateTime time => time.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        Guid guid => guid.ToString("D", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    // The shape only: base64url of a JSON array whose elements are strings or null. The values are compared, never
    // read. Gives the decoded JSON, or null when the value has another shape.
    private static byte[]? WellFormed(string value)
    {
        byte[] json;
        try
        {
            json = Base64Url.DecodeFromChars(value);
        }
        catch (FormatException)
        {
            return null;
        }

        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
            {
                return null;
            }

            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.String or JsonTokenType.Null:
                        continue;
                    case JsonTokenType.EndArray:
                        return reader.Read() ? null : json;
                    default:
                        return null;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

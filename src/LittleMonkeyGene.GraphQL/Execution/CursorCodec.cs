using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text.Json;
using HotChocolate.Language;
using HotChocolate.Types;

namespace LittleMonkeyGene;

/// <summary>
/// Writes and reads the cursors of root connections: the base64url form of a compact JSON array
/// <c>[signature, v1, v2, …]</c>, where the signature names the ordering's columns and directions, the appended key
/// included (<c>price:DESC|id:ASC</c>), and the values are the last row's values of those columns, written as the
/// literals of their scalars in <see cref="GraphQLScalars"/> (enums by member name). Nothing is read by type name:
/// the values are read back as the types the caller expects, through the scalars and the same conversion as a
/// property's literals, and anything else is refused with one message.
/// </summary>
/// <remarks>
/// A cursor is not signed. It only holds values of the last row the caller saw, so a forged one can only move the
/// start of a page; the filters still apply.
/// </remarks>
internal static class CursorCodec
{
    /// <summary>
    /// The message of every refused cursor.
    /// </summary>
    internal const string Refusal = "The cursor does not belong to this ordering.";

    /// <summary>
    /// Gives the signature of an ordering.
    /// </summary>
    /// <param name="columns">The ordering's columns by field name, in order, the appended key included.</param>
    /// <returns>The signature, such as <c>price:DESC|id:ASC</c>.</returns>
    internal static string Signature(IEnumerable<(string Name, bool Descending)> columns)
        => string.Join('|', columns.Select(c => c.Name + (c.Descending ? ":DESC" : ":ASC")));

    /// <summary>
    /// Writes a cursor.
    /// </summary>
    /// <param name="orderSignature">The signature of the ordering, from <see cref="Signature"/>.</param>
    /// <param name="values">The row's values of the ordering's columns, as their properties hold them.</param>
    /// <returns>The cursor.</returns>
    /// <exception cref="InvalidOperationException">A value has no scalar, or an enum value no member name.</exception>
    internal static string Encode(string orderSignature, IReadOnlyList<object?> values)
    {
        ArgumentNullException.ThrowIfNull(orderSignature);
        ArgumentNullException.ThrowIfNull(values);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(orderSignature);
            foreach (var value in values)
            {
                Write(writer, value);
            }

            writer.WriteEndArray();
        }

        return Base64Url.EncodeToString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Reads a cursor.
    /// </summary>
    /// <param name="cursor">The cursor, as the client sent it.</param>
    /// <param name="expectedSignature">The signature of the ordering the cursor is used with.</param>
    /// <param name="valueTypes">The CLR types of the ordering's columns, possibly <see cref="Nullable{T}"/>.</param>
    /// <returns>The values, one of each type (or <see langword="null"/> where the type allows it).</returns>
    /// <exception cref="GraphQLBadRequestException">
    /// The cursor is malformed, has another signature, or has a value that is not of its column's type.
    /// </exception>
    internal static IReadOnlyList<object?> Decode(string cursor, string expectedSignature, IReadOnlyList<Type> valueTypes)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(expectedSignature);
        ArgumentNullException.ThrowIfNull(valueTypes);
        try
        {
            using var json = JsonDocument.Parse(Base64Url.DecodeFromChars(cursor));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Array
                || root.GetArrayLength() != valueTypes.Count + 1
                || root[0].ValueKind != JsonValueKind.String
                || root[0].GetString() != expectedSignature)
            {
                throw Refused();
            }

            var values = new object?[valueTypes.Count];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = Read(root[i + 1], valueTypes[i]);
            }

            return values;
        }
        catch (GraphQLBadRequestException)
        {
            throw;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The cursor is wholly the client's: whatever it makes the readers throw (a lone surrogate, a number out
            // of range) is a refused cursor, never a server fault.
            throw Refused();
        }
    }

    private static void Write(Utf8JsonWriter writer, object? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        var type = value.GetType();
        if (type.IsEnum)
        {
            writer.WriteStringValue(Enum.GetName(type, value)
                ?? throw new InvalidOperationException($"The value {value} of {type.Name} has no member name, so it cannot be put in a cursor."));
            return;
        }

        var scalar = GraphQLScalars.Of(type)
            ?? throw new InvalidOperationException($"A value of type {type.Name} cannot be put in a cursor.");
        var literals = scalar.Literals;

        // A float travels as Hot Chocolate's Float, a double, which holds it exactly.
        var runtime = literals.RuntimeType.IsInstanceOfType(value)
            ? value
            : Convert.ChangeType(value, literals.RuntimeType, CultureInfo.InvariantCulture);
        switch (literals.ValueToLiteral(runtime))
        {
            case StringValueNode text:
                writer.WriteStringValue(text.Value);
                break;
            case IntValueNode number:
                writer.WriteRawValue(number.Value);
                break;
            case FloatValueNode number:
                writer.WriteRawValue(number.Value);
                break;
            case BooleanValueNode boolean:
                writer.WriteBooleanValue(boolean.Value);
                break;
            case var other:
                throw new InvalidOperationException($"The {scalar.Name} literal '{other}' cannot be put in a cursor.");
        }
    }

    private static object? Read(JsonElement element, Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        object? value;
        if (element.ValueKind == JsonValueKind.Null)
        {
            value = null;
        }
        else if (target.IsEnum)
        {
            // By member name; the conversion refuses anything else, numbers included.
            value = element.ValueKind == JsonValueKind.String ? element.GetString() : throw Refused();
        }
        else
        {
            var scalar = GraphQLScalars.Of(target) ?? throw Refused();
            IValueNode literal = element.ValueKind switch
            {
                JsonValueKind.String => new StringValueNode(element.GetString()!),
                JsonValueKind.Number => Utf8GraphQLParser.Syntax.ParseValueLiteral(element.GetRawText(), constant: true),
                JsonValueKind.True => BooleanValueNode.True,
                JsonValueKind.False => BooleanValueNode.False,
                _ => throw Refused(),
            };
            value = scalar.Literals.CoerceInputLiteral(literal);
        }

        return GraphQLValueConverter.TryConvert(value, type, out var result) ? result : throw Refused();
    }

    private static GraphQLBadRequestException Refused() => new(Refusal);
}

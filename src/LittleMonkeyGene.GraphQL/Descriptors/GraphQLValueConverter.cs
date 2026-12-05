using System.Globalization;

namespace LittleMonkeyGene;

/// <summary>
/// Converts a value as Hot Chocolate gives it (an argument or an input field) to the CLR type of the property it belongs
/// to, refusing values that do not fit: fractions for integers, out-of-range numbers and undefined enum members.
/// Floating-point targets may still round to the nearest representable value.
/// </summary>
internal static class GraphQLValueConverter
{
    /// <summary>
    /// Converts a value to <typeparamref name="TValue"/>.
    /// </summary>
    /// <typeparam name="TValue">The CLR type of the property.</typeparam>
    /// <param name="value">The value.</param>
    /// <param name="result">The converted value.</param>
    /// <returns>Whether the value fits <typeparamref name="TValue"/>.</returns>
    internal static bool TryConvert<TValue>(object? value, out TValue result)
    {
        result = default!;
        if (value is null)
        {
            // Reference types and nullable value types accept null.
            return default(TValue) is null;
        }

        if (value is TValue typed)
        {
            result = typed;
            return true;
        }

        var target = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
        object? converted;
        if (target.IsEnum)
        {
            converted = ToEnum(value, target);
        }
        else
        {
            NumberConversion.TryConvert(value, target, out converted);
        }

        if (converted is null)
        {
            return false;
        }

        // A boxed T unboxes to T and to T?.
        result = (TValue)converted;
        return true;
    }

    /// <summary>
    /// Converts a value to a type known only at run time, with the same rules as
    /// <see cref="TryConvert{TValue}(object?, out TValue)"/>.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="type">The CLR type of the property, possibly <see cref="Nullable{T}"/>.</param>
    /// <param name="result">The converted value, boxed; a boxed <c>T</c> for <c>T?</c>.</param>
    /// <returns>Whether the value fits <paramref name="type"/>.</returns>
    internal static bool TryConvert(object? value, Type type, out object? result)
    {
        result = null;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        if (value is null)
        {
            return !type.IsValueType || target != type;
        }

        if (target.IsInstanceOfType(value))
        {
            result = value;
            return true;
        }

        if (target.IsEnum)
        {
            result = ToEnum(value, target);
            return result is not null;
        }

        return NumberConversion.TryConvert(value, target, out result);
    }

    /// <summary>
    /// Takes an enum value by its GraphQL name (<c>OUT_OF_STOCK</c>) or its CLR name (<c>OutOfStock</c>); never by number,
    /// and never a combination of flags, which the schema leaves out.
    /// </summary>
    private static object? ToEnum(object value, Type enumType)
    {
        if (value is not string text)
        {
            return null;
        }

        foreach (var name in Enum.GetNames(enumType))
        {
            if (string.Equals(name, text, StringComparison.Ordinal)
                || string.Equals(GraphQLNames.ToEnumValue(name), text, StringComparison.Ordinal))
            {
                return Enum.Parse(enumType, name);
            }
        }

        return null;
    }
}

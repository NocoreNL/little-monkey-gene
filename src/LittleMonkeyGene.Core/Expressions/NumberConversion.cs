using System.Globalization;

namespace LittleMonkeyGene;

/// <summary>
/// Converts a boxed number to another numeric type, refusing what does not fit: fractions for integers, out-of-range
/// values, and non-finite floating-point values for <see cref="decimal"/>. Floating-point targets may still round to the
/// nearest representable value. Both adapters' value converters share this body and keep their own enum handling.
/// </summary>
internal static class NumberConversion
{
    /// <summary>
    /// Converts a number to a numeric type.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="target">The numeric type to convert to, not <see cref="Nullable{T}"/>.</param>
    /// <param name="result">The converted value, boxed.</param>
    /// <returns>Whether <paramref name="value"/> is a number that fits <paramref name="target"/>.</returns>
    internal static bool TryConvert(object value, Type target, out object? result)
    {
        result = null;
        if (!IsNumber(value) || !IsNumber(Type.GetTypeCode(target)))
        {
            return false;
        }

        try
        {
            var converted = Convert.ChangeType(value, target, CultureInfo.InvariantCulture);

            // Refuse a fraction rather than round it, and a finite value that does not fit a floating-point type.
            var fits = IsInteger(converted)
                ? Convert.ToDecimal(value, CultureInfo.InvariantCulture) == Convert.ToDecimal(converted, CultureInfo.InvariantCulture)
                : IsFinite(converted) || !IsFinite(value);
            if (fits)
            {
                result = converted;
            }

            return fits;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    /// Tells whether a value is a boxed integer type.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>Whether the value is a <see cref="sbyte"/> to <see cref="ulong"/>.</returns>
    internal static bool IsInteger(object value) => Type.GetTypeCode(value.GetType()) is >= TypeCode.SByte and <= TypeCode.UInt64;

    private static bool IsFinite(object value) => value switch
    {
        float f => float.IsFinite(f),
        double d => double.IsFinite(d),
        _ => true,
    };

    private static bool IsNumber(object value) => IsNumber(Type.GetTypeCode(value.GetType()));

    private static bool IsNumber(TypeCode code) => code is >= TypeCode.SByte and <= TypeCode.Decimal;
}

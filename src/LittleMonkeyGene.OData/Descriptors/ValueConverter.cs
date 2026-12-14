using System.Globalization;
using Microsoft.OData;

namespace LittleMonkeyGene;

/// <summary>
/// Converts a value as the OData library gives it (a parsed literal or a value read from a body) to the CLR type of
/// the property it belongs to, refusing values that do not fit: fractions for integers, out-of-range numbers and
/// undefined enum members. Floating-point targets may still round to the nearest representable value.
/// </summary>
internal static class ValueConverter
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
        if (!TryConvert(value, typeof(TValue), out var converted))
        {
            return false;
        }

        // A boxed T unboxes to T and to T?; null is only ever given for a type that accepts it.
        result = (TValue)converted!;
        return true;
    }

    /// <summary>
    /// Converts a value to a type known only at run time, as a property's (through <see cref="ODataProtocol"/>) or an
    /// operation parameter's type is.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="target">The CLR type to convert to; <see cref="Nullable{T}"/> accepts <see langword="null"/>.</param>
    /// <param name="result">The converted value, boxed.</param>
    /// <returns>Whether the value fits <paramref name="target"/>.</returns>
    internal static bool TryConvert(object? value, Type target, out object? result)
    {
        ArgumentNullException.ThrowIfNull(target);
        result = null;
        if (value is ODataEnumValue enumValue)
        {
            // ODataLib gives a parsed enum literal as its number ("0") and a body value as its name; a bare string
            // is only ever taken as a name.
            value = long.TryParse(enumValue.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
                ? number
                : enumValue.Value;
        }

        if (value is null)
        {
            // Reference types and nullable value types accept null.
            return !target.IsValueType || Nullable.GetUnderlyingType(target) is not null;
        }

        var underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (underlying.IsInstanceOfType(value))
        {
            result = value;
            return true;
        }

        result = underlying.IsEnum
            ? ToEnum(value, underlying)
            : NumberConversion.TryConvert(value, underlying, out var converted) ? converted : null;
        return result is not null;
    }

    private static object? ToEnum(object value, Type enumType)
    {
        var flags = enumType.IsDefined(typeof(FlagsAttribute), inherit: false);
        object? member;
        if (value is string text)
        {
            // Enum.TryParse also takes numbers, surrounding white space and comma lists; a name must be a defined
            // member, and only a flags enum takes a list of them (OData writes "A, B").
            var names = flags ? text.Split(',') : [text];
            for (var i = 0; i < names.Length; i++)
            {
                var name = i == 0 ? names[i] : names[i].TrimStart(' ');
                if (!Enum.IsDefined(enumType, name))
                {
                    return null;
                }
            }

            if (!Enum.TryParse(enumType, text, ignoreCase: false, out member))
            {
                return null;
            }
        }
        else if (NumberConversion.IsInteger(value))
        {
            try
            {
                // Range-checked against the underlying type first: Enum.ToObject would silently truncate.
                var underlying = System.Convert.ChangeType(value, Enum.GetUnderlyingType(enumType), CultureInfo.InvariantCulture);
                member = Enum.ToObject(enumType, underlying);
            }
            catch (OverflowException)
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        // A flags combination is not a defined member, but is a valid value when it sets only defined bits.
        var valid = flags ? (Bits(member) & ~DefinedBits(enumType)) == 0 : Enum.IsDefined(enumType, member);
        return valid ? member : null;
    }

    private static ulong DefinedBits(Type enumType)
    {
        ulong bits = 0;
        foreach (var defined in Enum.GetValuesAsUnderlyingType(enumType))
        {
            bits |= Bits(defined);
        }

        return bits;
    }

    /// <summary>
    /// The bits of an enum value or of its underlying integer; a negative value sets the high bits.
    /// </summary>
    private static ulong Bits(object value) => System.Convert.GetTypeCode(value) switch
    {
        TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64
            => unchecked((ulong)System.Convert.ToInt64(value, CultureInfo.InvariantCulture)),
        _ => System.Convert.ToUInt64(value, CultureInfo.InvariantCulture),
    };
}

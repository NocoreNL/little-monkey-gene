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
            return default(TValue) is null;
        }

        if (value is TValue typed)
        {
            result = typed;
            return true;
        }

        var target = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
        var converted = target.IsEnum ? ToEnum(value, target) : ToNumber(value, target);
        if (converted is null)
        {
            return false;
        }

        // A boxed T unboxes to T and to T?.
        result = (TValue)converted;
        return true;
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
        else if (IsInteger(value))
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

    private static object? ToNumber(object value, Type target)
    {
        if (!IsNumber(value) || !IsNumber(Type.GetTypeCode(target)))
        {
            return null;
        }

        try
        {
            var converted = System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture);

            // Refuse a fraction rather than round it, and a finite value that does not fit a floating-point type.
            var fits = IsInteger(converted)
                ? System.Convert.ToDecimal(value, CultureInfo.InvariantCulture) == System.Convert.ToDecimal(converted, CultureInfo.InvariantCulture)
                : IsFinite(converted) || !IsFinite(value);
            return fits ? converted : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static bool IsFinite(object value) => value switch
    {
        float f => float.IsFinite(f),
        double d => double.IsFinite(d),
        _ => true,
    };

    private static bool IsInteger(object value) => Type.GetTypeCode(value.GetType()) is >= TypeCode.SByte and <= TypeCode.UInt64;

    private static bool IsNumber(object value) => IsNumber(Type.GetTypeCode(value.GetType()));

    private static bool IsNumber(TypeCode code) => code is >= TypeCode.SByte and <= TypeCode.Decimal;
}

using System.Globalization;
using Microsoft.OData;

namespace LittleMonkeyGene;

/// <summary>
/// Converts a value as the OData library gives it (a parsed literal or a value read from a body) to the CLR type of
/// the property it belongs to, without losing information.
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
            value = enumValue.Value;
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
        object? member;
        if (value is string name)
        {
            if (!Enum.TryParse(enumType, name, ignoreCase: false, out member))
            {
                return null;
            }
        }
        else if (IsInteger(value))
        {
            try
            {
                member = Enum.ToObject(enumType, System.Convert.ToInt64(value, CultureInfo.InvariantCulture));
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

        // A flags combination is not a defined member, but is a valid value.
        var flags = enumType.IsDefined(typeof(FlagsAttribute), inherit: false);
        return flags || Enum.IsDefined(enumType, member) ? member : null;
    }

    private static object? ToNumber(object value, Type target)
    {
        if (!IsNumber(value) || !IsNumber(Type.GetTypeCode(target)))
        {
            return null;
        }

        try
        {
            var converted = System.Convert.ChangeType(value, target, CultureInfo.InvariantCulture);

            // Refuse a fraction rather than round it.
            var exact = !IsInteger(converted)
                || System.Convert.ToDecimal(value, CultureInfo.InvariantCulture) == System.Convert.ToDecimal(converted, CultureInfo.InvariantCulture);
            return exact ? converted : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    private static bool IsInteger(object value) => Type.GetTypeCode(value.GetType()) is >= TypeCode.SByte and <= TypeCode.UInt64;

    private static bool IsNumber(object value) => IsNumber(Type.GetTypeCode(value.GetType()));

    private static bool IsNumber(TypeCode code) => code is >= TypeCode.SByte and <= TypeCode.Decimal;
}

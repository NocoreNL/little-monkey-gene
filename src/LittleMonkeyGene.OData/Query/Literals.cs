using System.Linq.Expressions;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Turns values from a URL into expressions that Entity Framework Core sends as SQL parameters: a member read on a
/// captured closure, never a constant, so that one cached query serves every value.
/// </summary>
internal static class Literals
{
    /// <summary>
    /// Gives a value as the body of <c>() =&gt; value</c>.
    /// </summary>
    /// <typeparam name="TValue">The type of the value.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>A member read on a closure constant, of type <typeparamref name="TValue"/>.</returns>
    internal static Expression Of<TValue>(TValue value)
    {
        // The compiler captures the parameter in a closure, so the body reads a field of a constant: EF parameterises it.
        Expression<Func<TValue>> holder = () => value;
        return holder.Body;
    }

    /// <summary>
    /// Gives a literal of an EDM primitive type as a parameter of the matching CLR type, the same types the EDM model
    /// maps properties to.
    /// </summary>
    /// <param name="value">The value, as the OData parser gives it.</param>
    /// <param name="type">The EDM type of the literal.</param>
    /// <returns>A member read on a closure constant.</returns>
    /// <exception cref="ODataTranslationException">The type is not supported, or the value does not fit it.</exception>
    internal static Expression ForPrimitive(object? value, IEdmPrimitiveTypeReference type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var nullable = type.IsNullable;
        return type.PrimitiveKind() switch
        {
            EdmPrimitiveTypeKind.String => Typed<string?>(value, type),
            EdmPrimitiveTypeKind.Binary => Typed<byte[]?>(value, type),
            EdmPrimitiveTypeKind.Boolean => nullable ? Typed<bool?>(value, type) : Typed<bool>(value, type),
            EdmPrimitiveTypeKind.Byte => nullable ? Typed<byte?>(value, type) : Typed<byte>(value, type),
            EdmPrimitiveTypeKind.Int16 => nullable ? Typed<short?>(value, type) : Typed<short>(value, type),
            EdmPrimitiveTypeKind.Int32 => nullable ? Typed<int?>(value, type) : Typed<int>(value, type),
            EdmPrimitiveTypeKind.Int64 => nullable ? Typed<long?>(value, type) : Typed<long>(value, type),
            EdmPrimitiveTypeKind.Single => nullable ? Typed<float?>(value, type) : Typed<float>(value, type),
            EdmPrimitiveTypeKind.Double => nullable ? Typed<double?>(value, type) : Typed<double>(value, type),
            EdmPrimitiveTypeKind.Decimal => nullable ? Typed<decimal?>(value, type) : Typed<decimal>(value, type),
            EdmPrimitiveTypeKind.Guid => nullable ? Typed<Guid?>(value, type) : Typed<Guid>(value, type),
            EdmPrimitiveTypeKind.DateTimeOffset => nullable ? Typed<DateTimeOffset?>(value, type) : Typed<DateTimeOffset>(value, type),
            EdmPrimitiveTypeKind.Date => nullable ? Typed<DateOnly?>(value, type) : Typed<DateOnly>(value, type),
            EdmPrimitiveTypeKind.TimeOfDay => nullable ? Typed<TimeOnly?>(value, type) : Typed<TimeOnly>(value, type),
            EdmPrimitiveTypeKind.Duration => nullable ? Typed<TimeSpan?>(value, type) : Typed<TimeSpan>(value, type),
            _ => throw new ODataTranslationException($"$filter: literals of type {type.FullName()} are not supported."),
        };
    }

    /// <summary>
    /// Gives the CLR type of an EDM primitive type, the same types <see cref="ForPrimitive"/> produces.
    /// </summary>
    /// <param name="type">The EDM type.</param>
    /// <returns>The CLR type.</returns>
    /// <exception cref="ODataTranslationException">The type is not supported.</exception>
    internal static Type ClrType(IEdmPrimitiveTypeReference type)
    {
        ArgumentNullException.ThrowIfNull(type);

        // The type of a null literal of the nullable type, unwrapped again for a type that cannot be null.
        var clrType = ForPrimitive(null, EdmCoreModel.Instance.GetPrimitive(type.PrimitiveKind(), isNullable: true)).Type;
        return type.IsNullable ? clrType : Nullable.GetUnderlyingType(clrType) ?? clrType;
    }

    private static Expression Typed<TValue>(object? value, IEdmPrimitiveTypeReference type)
        => ValueConverter.TryConvert(value, out TValue result)
            ? Of(result)
            : throw new ODataTranslationException($"$filter: the value '{value}' is not a valid {type.FullName()}.");
}

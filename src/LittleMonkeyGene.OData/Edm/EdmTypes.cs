using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Maps CLR property types to EDM type references, creating an EDM enum type the first time an enum is seen.
/// </summary>
internal sealed class EdmTypes
{
    private static readonly Dictionary<Type, EdmPrimitiveTypeKind> Primitives = new()
    {
        [typeof(string)] = EdmPrimitiveTypeKind.String,
        [typeof(bool)] = EdmPrimitiveTypeKind.Boolean,
        [typeof(byte)] = EdmPrimitiveTypeKind.Byte,
        [typeof(short)] = EdmPrimitiveTypeKind.Int16,
        [typeof(int)] = EdmPrimitiveTypeKind.Int32,
        [typeof(long)] = EdmPrimitiveTypeKind.Int64,
        [typeof(float)] = EdmPrimitiveTypeKind.Single,
        [typeof(double)] = EdmPrimitiveTypeKind.Double,
        [typeof(decimal)] = EdmPrimitiveTypeKind.Decimal,
        [typeof(Guid)] = EdmPrimitiveTypeKind.Guid,
        [typeof(DateTimeOffset)] = EdmPrimitiveTypeKind.DateTimeOffset,
        [typeof(DateOnly)] = EdmPrimitiveTypeKind.Date,
        [typeof(TimeOnly)] = EdmPrimitiveTypeKind.TimeOfDay,
        [typeof(TimeSpan)] = EdmPrimitiveTypeKind.Duration,
        [typeof(byte[])] = EdmPrimitiveTypeKind.Binary,
    };

    private static readonly Dictionary<Type, EdmPrimitiveTypeKind> EnumUnderlying = new()
    {
        [typeof(byte)] = EdmPrimitiveTypeKind.Byte,
        [typeof(sbyte)] = EdmPrimitiveTypeKind.SByte,
        [typeof(short)] = EdmPrimitiveTypeKind.Int16,
        [typeof(int)] = EdmPrimitiveTypeKind.Int32,
        [typeof(long)] = EdmPrimitiveTypeKind.Int64,
    };

    private readonly EdmModel _model;
    private readonly string _namespace;
    private readonly Func<Type, string> _reserveName;
    private readonly Dictionary<Type, EdmEnumType?> _enums = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="EdmTypes"/> class.
    /// </summary>
    /// <param name="model">The model new enum types are added to.</param>
    /// <param name="schemaNamespace">The namespace of new enum types.</param>
    /// <param name="reserveName">Gives the EDM name of a new type, refusing one that is already taken.</param>
    internal EdmTypes(EdmModel model, string schemaNamespace, Func<Type, string> reserveName)
    {
        _model = model;
        _namespace = schemaNamespace;
        _reserveName = reserveName;
    }

    /// <summary>
    /// Gives the EDM type of a scalar property.
    /// </summary>
    /// <param name="clrType">The CLR type of the property, possibly <see cref="Nullable{T}"/>.</param>
    /// <param name="isNullable">Whether the property may be null.</param>
    /// <returns>The type reference, or <see langword="null"/> if the type is not supported.</returns>
    internal IEdmTypeReference? Reference(Type clrType, bool isNullable)
    {
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (Primitives.TryGetValue(type, out var kind))
        {
            return EdmCoreModel.Instance.GetPrimitive(kind, isNullable);
        }

        return type.IsEnum && Enum(type) is { } enumType ? new EdmEnumTypeReference(enumType, isNullable) : null;
    }

    private EdmEnumType? Enum(Type enumType)
    {
        if (_enums.TryGetValue(enumType, out var known))
        {
            return known;
        }

        EdmEnumType? result = null;
        if (EnumUnderlying.TryGetValue(System.Enum.GetUnderlyingType(enumType), out var underlying))
        {
            result = new EdmEnumType(
                _namespace,
                _reserveName(enumType),
                underlying,
                enumType.IsDefined(typeof(FlagsAttribute), inherit: false));

            // Both lists are in the same order; neither needs dynamic code, unlike Enum.GetValues(Type).
            var names = System.Enum.GetNames(enumType);
            var values = System.Enum.GetValuesAsUnderlyingType(enumType);
            for (var i = 0; i < names.Length; i++)
            {
                var value = Convert.ToInt64(values.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
                result.AddMember(names[i], new EdmEnumMemberValue(value));
            }

            _model.AddElement(result);
        }

        _enums[enumType] = result;
        return result;
    }
}

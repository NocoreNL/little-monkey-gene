using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Maps CLR types to EDM type references, creating an EDM enum or complex type the first time an enum or a record is
/// seen.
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
    private readonly Dictionary<Type, RecordEntry> _records = [];
    private readonly Dictionary<Type, EdmComplexType?> _complex = [];
    private List<(Type ClrType, IEdmSchemaType Type)>? _pending;

    /// <summary>
    /// Initializes a new instance of the <see cref="EdmTypes"/> class.
    /// </summary>
    /// <param name="model">The model new enum and complex types are added to.</param>
    /// <param name="schemaNamespace">The namespace of new enum and complex types.</param>
    /// <param name="reserveName">Gives the EDM name of a new type, refusing one that is already taken.</param>
    internal EdmTypes(EdmModel model, string schemaNamespace, Func<Type, string> reserveName)
    {
        _model = model;
        _namespace = schemaNamespace;
        _reserveName = reserveName;
    }

    /// <summary>
    /// Makes record types known, so that <see cref="Reference"/> maps them to complex types. A record type already
    /// known keeps its first description.
    /// </summary>
    /// <param name="records">The record types an operation refers to.</param>
    internal void AddRecords(IEnumerable<RecordEntry> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (var record in records)
        {
            _records.TryAdd(record.ClrType, record);
        }
    }

    /// <summary>
    /// Gives the record of every complex type in the model, so that a complex value can be read through its getters.
    /// </summary>
    /// <returns>The records by their complex types.</returns>
    internal IReadOnlyDictionary<IEdmComplexType, RecordEntry> Records()
        => _complex
            .Where(c => c.Value is not null && _records.ContainsKey(c.Key))
            .ToDictionary(c => (IEdmComplexType)c.Value!, c => _records[c.Key]);

    /// <summary>
    /// Starts holding back the enum and complex types created from here on: they are neither added to the model nor
    /// given their names until <see cref="Commit"/>, and <see cref="Rollback"/> forgets them, so that what is mapped
    /// for an operation that is left out leaves nothing behind.
    /// </summary>
    internal void Begin() => _pending = [];

    /// <summary>
    /// Names the types created since <see cref="Begin"/> and adds them to the model.
    /// </summary>
    /// <exception cref="InvalidOperationException">The name of a type is taken.</exception>
    internal void Commit()
    {
        var pending = _pending ?? [];
        _pending = null;
        foreach (var (clrType, type) in pending)
        {
            _reserveName(clrType);
            _model.AddElement(type);
        }
    }

    /// <summary>
    /// Forgets the types created since <see cref="Begin"/>.
    /// </summary>
    internal void Rollback()
    {
        var pending = _pending ?? [];
        _pending = null;
        foreach (var (clrType, _) in pending)
        {
            _enums.Remove(clrType);
            _complex.Remove(clrType);
        }
    }

    /// <summary>
    /// Gives the EDM type of a scalar property: a primitive or an enum.
    /// </summary>
    /// <param name="clrType">The CLR type of the property, possibly <see cref="Nullable{T}"/>.</param>
    /// <param name="isNullable">Whether the property may be null.</param>
    /// <returns>The type reference, or <see langword="null"/> if the type is not supported.</returns>
    internal IEdmTypeReference? Scalar(Type clrType, bool isNullable)
    {
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (Primitives.TryGetValue(type, out var kind))
        {
            return EdmCoreModel.Instance.GetPrimitive(kind, isNullable);
        }

        return type.IsEnum && Enum(type) is { } enumType ? new EdmEnumTypeReference(enumType, isNullable) : null;
    }

    /// <summary>
    /// Gives the EDM type of an operation's parameter or result: a scalar (<see cref="Scalar"/>), a record made known
    /// by <see cref="AddRecords"/> as a complex type, or an <see cref="IReadOnlyList{T}"/>, <see cref="List{T}"/>,
    /// <see cref="IEnumerable{T}"/> or array of one of those as a collection. The elements of a collection are
    /// nullable when they are <see cref="Nullable{T}"/>.
    /// </summary>
    /// <param name="clrType">The CLR type, possibly <see cref="Nullable{T}"/>.</param>
    /// <param name="isNullable">Whether the value may be null; ignored for a collection.</param>
    /// <returns>The type reference, or <see langword="null"/> if the type, or a member of a record, is not supported.</returns>
    internal IEdmTypeReference? Reference(Type clrType, bool isNullable)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        if (Scalar(clrType, isNullable) is { } scalar)
        {
            return scalar;
        }

        if (_records.TryGetValue(clrType, out var record))
        {
            return Complex(record) is { } complex ? new EdmComplexTypeReference(complex, isNullable) : null;
        }

        return ElementOf(clrType) is { } element && Reference(element, Nullable.GetUnderlyingType(element) is not null) is { } elementType
            ? new EdmCollectionTypeReference(new EdmCollectionType(elementType))
            : null;
    }

    /// <summary>
    /// Gives the element type of a collection type an operation may take or return.
    /// </summary>
    private static Type? ElementOf(Type type)
    {
        if (type.IsArray)
        {
            return type.GetArrayRank() == 1 ? type.GetElementType() : null;
        }

        if (!type.IsGenericType)
        {
            return null;
        }

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(IReadOnlyList<>) || definition == typeof(List<>) || definition == typeof(IEnumerable<>)
            ? type.GetGenericArguments()[0]
            : null;
    }

    /// <summary>
    /// Gives the complex type of a record, creating it on first use. It is registered before its members are mapped, so
    /// that a record that refers to itself maps; a record with a member that has no EDM type has none, and is removed.
    /// </summary>
    private EdmComplexType? Complex(RecordEntry record)
    {
        if (_complex.TryGetValue(record.ClrType, out var known))
        {
            return known;
        }

        var complex = new EdmComplexType(_namespace, NameOf(record.ClrType));
        _complex[record.ClrType] = complex;
        foreach (var member in record.Members)
        {
            var single = member.RecordType ?? member.ClrType;
            var type = member.IsCollection
                ? Reference(single, isNullable: false) is { } element ? new EdmCollectionTypeReference(new EdmCollectionType(element)) : null
                : Reference(single, member.IsNullable);
            if (type is null)
            {
                _complex[record.ClrType] = null;
                return null;
            }

            complex.AddStructuralProperty(member.Name, type);
        }

        Created(record.ClrType, complex);
        return complex;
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
                NameOf(enumType),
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

            Created(enumType, result);
        }

        _enums[enumType] = result;
        return result;
    }

    /// <summary>
    /// Gives the EDM name of a new type: reserved now, or at <see cref="Commit"/> while types are held back.
    /// </summary>
    private string NameOf(Type clrType) => _pending is null ? _reserveName(clrType) : clrType.Name;

    /// <summary>
    /// Adds a new type to the model, or holds it back until <see cref="Commit"/>.
    /// </summary>
    private void Created(Type clrType, IEdmSchemaType type)
    {
        if (_pending is null)
        {
            _model.AddElement(type);
        }
        else
        {
            _pending.Add((clrType, type));
        }
    }
}

using HotChocolate.Types;

namespace LittleMonkeyGene;

/// <summary>
/// The one table of the scalars the adapter supports: for each CLR type the Hot Chocolate 16 scalar that carries it,
/// whether its values have an order, and an instance that reads and writes its literals. The schema model names
/// properties' types from it, the schema registers its scalars from it, <c>where</c> reads literals with it, and cursors
/// encode and decode values with it; a type missing here is left out of the schema, so nothing can reach a scalar the
/// rest cannot read.
/// </summary>
internal static class GraphQLScalars
{
    // Single-precision floats travel as Hot Chocolate's Float, a double, which holds every float exactly.
    private static readonly Scalar[] All =
    [
        new(typeof(int), () => new IntType(), HasOrder: true),
        new(typeof(long), () => new LongType(), HasOrder: true),
        new(typeof(short), () => new ShortType(), HasOrder: true),
        new(typeof(byte), () => new UnsignedByteType(), HasOrder: true),
        new(typeof(decimal), () => new DecimalType(), HasOrder: true),
        new(typeof(double), () => new FloatType(), HasOrder: true),
        new(typeof(float), () => new FloatType(), HasOrder: true),
        new(typeof(bool), () => new BooleanType(), HasOrder: false),
        new(typeof(string), () => new StringType(), HasOrder: true),
        new(typeof(Guid), () => new UuidType(), HasOrder: false),
        new(typeof(DateTimeOffset), () => new DateTimeType(), HasOrder: true),
        new(typeof(DateOnly), () => new DateType(), HasOrder: true),
        new(typeof(TimeOnly), () => new LocalTimeType(), HasOrder: true),
        new(typeof(TimeSpan), () => new DurationType(), HasOrder: true),
        new(typeof(byte[]), () => new Base64StringType(), HasOrder: false),
    ];

    private static readonly Dictionary<Type, Scalar> ByClrType = All.ToDictionary(s => s.ClrType);

    private static readonly Dictionary<string, Scalar> ByName = All
        .GroupBy(s => s.Name, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    /// <summary>
    /// Gets the names of the scalars, which no entity or enum type may take.
    /// </summary>
    internal static IEnumerable<string> Names => ByName.Keys;

    /// <summary>
    /// Finds the scalar of a CLR type.
    /// </summary>
    /// <param name="clrType">The CLR type, not <see cref="Nullable{T}"/>.</param>
    /// <returns>The scalar, or <see langword="null"/> if the type has none.</returns>
    internal static Scalar? Of(Type clrType) => ByClrType.GetValueOrDefault(clrType);

    /// <summary>
    /// Finds a scalar by its GraphQL name.
    /// </summary>
    /// <param name="name">The name, such as <c>Int</c>.</param>
    /// <returns>The scalar, or <see langword="null"/> if no scalar of the table has the name (an enum, for one).</returns>
    internal static Scalar? Named(string name) => ByName.GetValueOrDefault(name);

    /// <summary>
    /// Tells whether the values of a scalar or enum have an order that <c>gt</c>, <c>lt</c> and <c>order</c> use; enums
    /// are ordered by their members' values.
    /// </summary>
    /// <param name="typeName">The scalar's or enum's GraphQL name.</param>
    /// <returns>Whether the values are ordered.</returns>
    internal static bool HasOrder(string typeName) => Named(typeName)?.HasOrder ?? true;

    /// <summary>
    /// Creates new instances of the scalars a schema uses that the GraphQL specification does not define, to register
    /// with the schema (an instance belongs to one schema).
    /// </summary>
    /// <param name="names">The names of the scalars the schema uses.</param>
    /// <returns>The scalar types.</returns>
    internal static IEnumerable<ScalarType> Create(IEnumerable<string> names)
        => names
            .Distinct(StringComparer.Ordinal)
            .Where(n => n is not ("Int" or "Float" or "String" or "Boolean" or "ID"))
            .Select(Named)
            .OfType<Scalar>()
            .Select(s => s.Create());

    /// <summary>
    /// A scalar of the table.
    /// </summary>
    /// <param name="ClrType">The CLR type it carries.</param>
    /// <param name="Create">Creates an instance to register with a schema.</param>
    /// <param name="HasOrder">Whether its values have an order.</param>
    internal sealed record Scalar(Type ClrType, Func<ScalarType> Create, bool HasOrder)
    {
        /// <summary>
        /// Gets an instance that belongs to no schema, which reads and writes literals of the scalar.
        /// </summary>
        /// <remarks>
        /// One instance serves every request at once, which is safe on Hot Chocolate 16.7.8 (checked against its
        /// source): <c>CoerceInputLiteral</c> and <c>ValueToLiteral</c> of these scalars read only fields their
        /// constructors set and never change (the bounds of the number types, the formats and the compiled
        /// <see cref="System.Text.RegularExpressions.Regex"/> of the date and time types, the format of
        /// <see cref="UuidType"/>), and none of them uses the type converter or anything else that schema
        /// initialisation sets, which these instances never go through. A test coerces literals of every scalar here
        /// from many tasks at once; re-check both when Hot Chocolate is upgraded.
        /// </remarks>
        internal ScalarType Literals { get; } = Create();

        /// <summary>
        /// Gets the scalar's GraphQL name.
        /// </summary>
        internal string Name => Literals.Name;
    }
}

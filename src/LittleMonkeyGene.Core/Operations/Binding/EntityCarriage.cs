using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// Decides whether an operation's value result could carry entities past their filters: an entity type of its own or
/// a type related to one, a sequence of those, or a type with a member that could. Such results are refused, because
/// only the entity shapes (the entity, a query or a list of it) are filtered and read again.
/// </summary>
internal static class EntityCarriage
{
    // Generic collections whose type arguments are all that their elements are made of.
    private static readonly HashSet<Type> KnownCollections =
    [
        typeof(IEnumerable<>), typeof(IReadOnlyCollection<>), typeof(IReadOnlyList<>), typeof(ICollection<>), typeof(IList<>),
        typeof(List<>), typeof(HashSet<>), typeof(IReadOnlySet<>), typeof(ISet<>), typeof(IReadOnlyDictionary<,>),
        typeof(IDictionary<,>), typeof(Dictionary<,>), typeof(KeyValuePair<,>),
    ];

    /// <summary>
    /// Gives the message that refuses a result type.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The message.</returns>
    internal static string Message(OperationBinding operation)
        => $"The operation {operation.Name} returns {TypeNames.Of(operation.ResultType)}, which can carry entities without their "
            + "filters; return the entity, IQueryable<T>, IReadOnlyList<T> or T[] instead.";

    /// <summary>
    /// Checks at model build whether a value result type could carry entities. The result type itself is annotated, so
    /// its members and interfaces are read in a trimmed or Native AOT application as well, and the types of its
    /// members and elements are refused when they are entity types or related to one. Their own members are not
    /// annotated: unless the generator checked the result at compile time
    /// (<see cref="OperationBinding.ResultCheckedAtCompileTime"/>), they are scanned too, and a type whose members cannot
    /// be read is refused (see <see cref="Nested"/>).
    /// </summary>
    /// <param name="operation">The operation, whose value result is checked.</param>
    /// <param name="entityTypes">The exposed entity types.</param>
    /// <returns>The message that refuses the result type, or <see langword="null"/> when it is accepted.</returns>
    internal static string? Check(OperationBinding operation, IReadOnlySet<Type> entityTypes)
        => TopLevel(operation.ResultType, entityTypes, deep: !operation.ResultCheckedAtCompileTime) switch
        {
            { Refused: false } => null,
            { Opaque: { } opaque } => $"The operation {operation.Name} returns {TypeNames.Of(operation.ResultType)}, whose member "
                + $"type {TypeNames.Of(opaque)} cannot be inspected in this build; register the operation through the generated "
                + "code, or return a type without nested records.",
            _ => Message(operation),
        };

    /// <summary>
    /// Decides at run time whether a value is an entity, or a sequence whose first element is one, of an exposed
    /// entity type or a type derived from one. The model refuses result types that could hold one; this catches what
    /// slips past the declared type.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the value carries an entity.</returns>
    internal static bool Carries(ApiModel model, object? value)
    {
        if (value is null or string)
        {
            return false;
        }

        if (IsEntity(model, value))
        {
            return true;
        }

        if (value is not IEnumerable sequence)
        {
            return false;
        }

        var enumerator = sequence.GetEnumerator();
        try
        {
            return enumerator.MoveNext() && enumerator.Current is { } first && IsEntity(model, first);
        }
        finally
        {
            (enumerator as IDisposable)?.Dispose();
        }
    }

    private static bool IsEntity(ApiModel model, object value)
    {
        for (var type = value.GetType(); type is not null; type = type.BaseType)
        {
            if (model.FindEntity(type) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsScalar(Type type)
        => type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime)
            || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) || type == typeof(Guid) || type == typeof(DateOnly)
            || type == typeof(TimeOnly);

    // object, a base type or interface of an entity, an entity type that has no set, a type derived from one.
    private static bool IsEntityLike(Type type, IReadOnlySet<Type> entityTypes)
        => entityTypes.Any(e => e.IsAssignableFrom(type) || type.IsAssignableFrom(e));

    // The first type that carries, or else the first that cannot be inspected; accepted when every type is.
    private static Verdict All(IEnumerable<Type> types, Func<Type, Verdict> check)
    {
        Verdict? opaque = null;
        foreach (var type in types)
        {
            var verdict = check(type);
            if (verdict.Refused && verdict.Opaque is null)
            {
                return verdict;
            }

            if (verdict.Refused)
            {
                opaque ??= verdict;
            }
        }

        return opaque ?? Verdict.Accepted;
    }

    private static Verdict TopLevel([DynamicallyAccessedMembers(Trimming.ResultMembers)] Type type, IReadOnlySet<Type> entityTypes, bool deep)
    {
        HashSet<Type> visited = [type];
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return Nested(underlying, entityTypes, visited, deep);
        }

        if (IsScalar(type))
        {
            return Verdict.Accepted;
        }

        if (IsEntityLike(type, entityTypes))
        {
            return Verdict.Carries;
        }

        if (type.IsArray)
        {
            return Nested(type.GetElementType()!, entityTypes, visited, deep);
        }

        // A known collection is made of its type arguments only; its own members (a comparer, key views) are not data.
        if (type.IsGenericType && KnownCollections.Contains(type.GetGenericTypeDefinition()))
        {
            return All(type.GetGenericArguments(), a => Nested(a, entityTypes, visited, deep));
        }

        // The elements of every sequence the type is, and then its own members: a sequence can carry more than its elements.
        var interfaces = type.IsInterface ? [type, .. type.GetInterfaces()] : type.GetInterfaces();
        var elements = interfaces
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .ToList();
        if (elements.Count == 0 && typeof(IEnumerable).IsAssignableFrom(type))
        {
            // A sequence of object.
            return Verdict.Carries;
        }

        var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => p.PropertyType)
            .Concat(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.FieldType));

        // The interfaces an interface result extends keep their list, not their members, so they are checked as nested
        // types are: only the known collections pass.
        var bases = type.IsInterface ? interfaces.Skip(1).Where(i => i != typeof(IEnumerable)) : [];
        return All(elements.Concat(members).Concat(bases), t => Nested(t, entityTypes, visited, deep));
    }

    /// <summary>
    /// Checks the type of a member or element of a result. It is refused when it is an entity type or related to one.
    /// Unless <paramref name="deep"/> is off, which trusts the generator's compile-time check of everything below, its
    /// own members are scanned too, whose metadata the trimmer may have removed; that scan fails closed: a type is
    /// accepted only when it is a scalar, an array or known collection of accepted types, or a class or struct whose
    /// public properties and fields can be read, are not all gone, and are accepted themselves.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="entityTypes">The exposed entity types.</param>
    /// <param name="visited">The types being checked, so that a type that refers to itself ends the check.</param>
    /// <param name="deep">Whether to scan the type's own members.</param>
    /// <returns>Whether the type carries an entity, cannot be inspected, or is accepted.</returns>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2070",
        Justification = "Fails closed: when the trimmer removed a type's members, the scan finds none and refuses the type.")]
    private static Verdict Nested(Type type, IReadOnlySet<Type> entityTypes, HashSet<Type> visited, bool deep)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (IsScalar(type))
        {
            return Verdict.Accepted;
        }

        if (IsEntityLike(type, entityTypes))
        {
            return Verdict.Carries;
        }

        if (!deep || !visited.Add(type))
        {
            return Verdict.Accepted;
        }

        if (type.IsArray)
        {
            return Nested(type.GetElementType()!, entityTypes, visited, deep);
        }

        if (type.IsGenericType && KnownCollections.Contains(type.GetGenericTypeDefinition()))
        {
            return All(type.GetGenericArguments(), a => Nested(a, entityTypes, visited, deep));
        }

        if (typeof(IEnumerable).IsAssignableFrom(type) || type.IsInterface)
        {
            // Without the interface list a sequence's elements are known only for the collections above, whose type
            // arguments are all its elements; any other sequence or interface cannot be inspected.
            return Verdict.Uninspectable(type);
        }

        var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => p.PropertyType)
            .Concat(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.FieldType))
            .ToList();
        return members.Count == 0
            ? Verdict.Uninspectable(type)
            : All(members, member => Nested(member, entityTypes, visited, deep));
    }

    /// <summary>
    /// What the check found about a type.
    /// </summary>
    /// <param name="Refused">Whether the type is refused.</param>
    /// <param name="Opaque">The type that could not be inspected, when that is why; <see langword="null"/> when the type carries an entity or is accepted.</param>
    private readonly record struct Verdict(bool Refused, Type? Opaque)
    {
        internal static Verdict Accepted => new(false, null);

        internal static Verdict Carries => new(true, null);

        internal static Verdict Uninspectable(Type type) => new(true, type);
    }
}

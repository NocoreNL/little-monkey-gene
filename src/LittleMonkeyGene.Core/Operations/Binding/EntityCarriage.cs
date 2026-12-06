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
    /// Decides at model build whether a value result type could carry entities. The result type itself is annotated, so
    /// its members and interfaces are read in a trimmed or Native AOT application as well; the types of its members are
    /// not, and are checked so that a type whose members cannot be read is refused (see <see cref="NestedCanCarry"/>).
    /// </summary>
    /// <param name="type">The result type.</param>
    /// <param name="entityTypes">The exposed entity types.</param>
    /// <returns><see langword="true"/> when the type could carry an entity.</returns>
    internal static bool CanCarry([DynamicallyAccessedMembers(Trimming.ResultMembers)] Type type, IReadOnlySet<Type> entityTypes)
    {
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null)
        {
            return NestedCanCarry(underlying, entityTypes, []);
        }

        if (IsScalar(type))
        {
            return false;
        }

        if (IsEntityLike(type, entityTypes))
        {
            return true;
        }

        HashSet<Type> visited = [type];
        if (type.IsArray)
        {
            return NestedCanCarry(type.GetElementType()!, entityTypes, visited);
        }

        // A known collection is made of its type arguments only; its own members (a comparer, key views) are not data.
        if (type.IsGenericType && KnownCollections.Contains(type.GetGenericTypeDefinition()))
        {
            return type.GetGenericArguments().Any(a => NestedCanCarry(a, entityTypes, visited));
        }

        // The elements of every sequence the type is, and then its own members: a sequence can carry more than its elements.
        var interfaces = type.IsInterface ? [type, .. type.GetInterfaces()] : type.GetInterfaces();
        var elements = interfaces
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .ToList();
        if (elements.Any(e => NestedCanCarry(e, entityTypes, visited)))
        {
            return true;
        }

        if (elements.Count == 0 && typeof(IEnumerable).IsAssignableFrom(type))
        {
            // A sequence of object.
            return true;
        }

        var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => p.PropertyType)
            .Concat(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.FieldType));

        // The interfaces an interface result extends keep their list, not their members, so they are checked as nested
        // types are: only the known collections pass.
        var bases = type.IsInterface ? interfaces.Skip(1).Where(i => i != typeof(IEnumerable)) : [];
        return members.Any(member => NestedCanCarry(member, entityTypes, visited))
            || bases.Any(i => NestedCanCarry(i, entityTypes, visited));
    }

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

    /// <summary>
    /// Checks the type of a member or element of a result, whose metadata the trimmer may have removed. It fails
    /// closed: a type is accepted only when it is a scalar, an array or known collection of accepted types, or a class
    /// or struct whose public properties and fields can be read, are not all gone, and are accepted themselves.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="entityTypes">The exposed entity types.</param>
    /// <param name="visited">The types being checked, so that a type that refers to itself ends the check.</param>
    /// <returns><see langword="true"/> when the type could carry an entity, or cannot be shown not to.</returns>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2070",
        Justification = "Fails closed: when the trimmer removed a type's members, the scan finds none and refuses the type.")]
    private static bool NestedCanCarry(Type type, IReadOnlySet<Type> entityTypes, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (IsScalar(type))
        {
            return false;
        }

        if (IsEntityLike(type, entityTypes))
        {
            return true;
        }

        if (!visited.Add(type))
        {
            return false;
        }

        if (type.IsArray)
        {
            return NestedCanCarry(type.GetElementType()!, entityTypes, visited);
        }

        if (type.IsGenericType && KnownCollections.Contains(type.GetGenericTypeDefinition()))
        {
            return type.GetGenericArguments().Any(a => NestedCanCarry(a, entityTypes, visited));
        }

        if (typeof(IEnumerable).IsAssignableFrom(type) || type.IsInterface)
        {
            // Without the interface list a sequence's elements are known only for the collections above, whose type
            // arguments are all its elements; any other sequence or interface is refused.
            return true;
        }

        var members = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Select(p => p.PropertyType)
            .Concat(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.FieldType))
            .ToList();
        return members.Count == 0 || members.Any(member => NestedCanCarry(member, entityTypes, visited));
    }
}

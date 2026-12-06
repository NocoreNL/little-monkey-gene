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
    /// <summary>
    /// Gives the message that refuses a result type.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The message.</returns>
    internal static string Message(OperationBinding operation)
        => $"The operation {operation.Name} returns {TypeNames.Of(operation.ResultType)}, which can carry entities without their "
            + "filters; return the entity, IQueryable<T>, IReadOnlyList<T> or T[] instead.";

    /// <summary>
    /// Decides at model build whether a value result type could carry entities.
    /// </summary>
    /// <param name="type">The result type.</param>
    /// <param name="entityTypes">The exposed entity types.</param>
    /// <returns><see langword="true"/> when the type could carry an entity.</returns>
    internal static bool CanCarry(Type type, IReadOnlySet<Type> entityTypes) => CanCarry(type, entityTypes, []);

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

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2070",
        Justification = "Runs at model build; a member the trimmer removed is not part of the result and cannot carry an entity.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2075",
        Justification = "Runs at model build; a member the trimmer removed is not part of the result and cannot carry an entity.")]
    private static bool CanCarry(Type type, IReadOnlySet<Type> entityTypes, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(DateTime)
            || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) || type == typeof(Guid) || type == typeof(DateOnly)
            || type == typeof(TimeOnly))
        {
            return false;
        }

        // object, a base type or interface of an entity, an entity type that has no set, a type derived from one.
        if (entityTypes.Any(e => e.IsAssignableFrom(type) || type.IsAssignableFrom(e)))
        {
            return true;
        }

        if (!visited.Add(type))
        {
            return false;
        }

        var interfaces = type.IsInterface ? [type, .. type.GetInterfaces()] : type.GetInterfaces();
        var elements = interfaces
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(i => i.GetGenericArguments()[0])
            .ToList();
        if (elements.Count > 0)
        {
            return elements.Any(e => CanCarry(e, entityTypes, visited));
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            // A sequence of object.
            return true;
        }

        var owners = type.IsInterface ? interfaces : [type];
        return owners.Any(owner =>
            owner.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0)
                .Select(p => p.PropertyType)
                .Concat(owner.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(f => f.FieldType))
                .Any(member => CanCarry(member, entityTypes, visited)));
    }
}

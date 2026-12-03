using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The allow-list for lambdas written by callers: the node types, declaring types and methods the guard rewriter
/// accepts. Anything not listed here is refused.
/// </summary>
internal static class LambdaGrammar
{
    private static readonly HashSet<ExpressionType> NodeTypes =
    [
        ExpressionType.Lambda,
        ExpressionType.Parameter,
        ExpressionType.Constant,
        ExpressionType.MemberAccess,
        ExpressionType.Call,
        ExpressionType.Conditional,
        ExpressionType.Default,
        ExpressionType.Not,
        ExpressionType.Negate,
        ExpressionType.Convert,
        ExpressionType.ConvertChecked,
        ExpressionType.Add,
        ExpressionType.AddChecked,
        ExpressionType.Subtract,
        ExpressionType.SubtractChecked,
        ExpressionType.Multiply,
        ExpressionType.MultiplyChecked,
        ExpressionType.Divide,
        ExpressionType.Modulo,
        ExpressionType.Equal,
        ExpressionType.NotEqual,
        ExpressionType.LessThan,
        ExpressionType.LessThanOrEqual,
        ExpressionType.GreaterThan,
        ExpressionType.GreaterThanOrEqual,
        ExpressionType.AndAlso,
        ExpressionType.OrElse,
        ExpressionType.Coalesce,
    ];

    private static readonly HashSet<Type> DeclaringTypes =
    [
        typeof(string),
        typeof(Math),
        typeof(DateTime),
        typeof(DateTimeOffset),
        typeof(DateOnly),
        typeof(TimeOnly),
        typeof(TimeSpan),
        typeof(Guid),
        typeof(decimal),
        typeof(DbFunctionsExtensions),
    ];

    // Collection types whose sequences are fully described by their type arguments. Any other enumerable type may be
    // a sequence of entities through an interface it implements, which cannot be inspected without trimming
    // annotations, so it counts as carrying entity data.
    private static readonly HashSet<Type> TransparentCollections =
    [
        typeof(IEnumerable<>),
        typeof(ICollection<>),
        typeof(IList<>),
        typeof(IReadOnlyCollection<>),
        typeof(IReadOnlyList<>),
        typeof(ISet<>),
        typeof(IReadOnlySet<>),
        typeof(List<>),
        typeof(HashSet<>),
    ];

    private static readonly HashSet<string> EnumerableMethods =
    [
        nameof(Enumerable.Any),
        nameof(Enumerable.All),
        nameof(Enumerable.Count),
        nameof(Enumerable.LongCount),
        nameof(Enumerable.Where),
        nameof(Enumerable.Select),
        nameof(Enumerable.Contains),
        nameof(Enumerable.Min),
        nameof(Enumerable.Max),
        nameof(Enumerable.Sum),
        nameof(Enumerable.Average),
    ];

    /// <summary>
    /// Decides whether a node type may appear in a lambda at all.
    /// </summary>
    internal static bool IsAcceptedNodeType(ExpressionType nodeType) => NodeTypes.Contains(nodeType);

    /// <summary>
    /// Decides whether the members, methods and operators of a type may be used on values that are not entities:
    /// <see cref="string"/>, <see cref="Math"/>, the date and time types, <see cref="Guid"/>, <see cref="decimal"/>,
    /// <see cref="Nullable{T}"/> and <see cref="DbFunctionsExtensions"/>.
    /// </summary>
    internal static bool IsAcceptedDeclaringType(Type? type)
        => type is not null
            && (DeclaringTypes.Contains(type)
                || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>)));

    /// <summary>
    /// Decides whether a method is an accepted operator of <see cref="Enumerable"/>.
    /// </summary>
    internal static bool IsEnumerableMethod(MethodInfo method)
        => method.DeclaringType == typeof(Enumerable) && EnumerableMethods.Contains(method.Name);

    /// <summary>
    /// Decides whether a method is <c>MemoryExtensions.Contains(span, value)</c>, which C# 14 binds to for
    /// <c>array.Contains(value)</c> on a captured array.
    /// </summary>
    internal static bool IsSpanContains(MethodInfo method)
        => method.DeclaringType == typeof(MemoryExtensions)
            && method.Name == nameof(MemoryExtensions.Contains)
            && method.IsGenericMethod
            && method.GetParameters().Length == 2;

    /// <summary>
    /// Decides whether a method is the implicit conversion of an array to a <see cref="ReadOnlySpan{T}"/> or
    /// <see cref="Span{T}"/>, which C# 14 inserts for <see cref="IsSpanContains"/>.
    /// </summary>
    internal static bool IsArrayToSpan(MethodInfo method)
        => method.Name == "op_Implicit"
            && method.DeclaringType is { IsGenericType: true } declaring
            && (declaring.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>)
                || declaring.GetGenericTypeDefinition() == typeof(Span<>))
            && method.GetParameters() is [{ ParameterType.IsArray: true }];

    /// <summary>
    /// Decides whether a member is <see cref="EF.Functions"/>, the receiver of the <see cref="DbFunctionsExtensions"/> methods.
    /// </summary>
    internal static bool IsEfFunctions(MemberInfo member)
        => member.DeclaringType == typeof(EF) && member.Name == nameof(EF.Functions);

    /// <summary>
    /// Decides whether values of a type can carry entity data: an entity, a query, or any type built from an
    /// entity type, such as a sequence of entities, an array of them, or a generic type over one. An enumerable type
    /// other than <see cref="string"/>, an array or a transparent collection type also counts, because it may be a
    /// sequence of entities through an interface. A node of such a type is only accepted as a bound lambda parameter
    /// or a registered navigation.
    /// </summary>
    internal static bool ReachesEntityData(Type type, EntityModelIndex index)
    {
        if (index.IsEntity(type) || typeof(IQueryable).IsAssignableFrom(type) || index.IsEntitySequence(type, out _))
        {
            return true;
        }

        if (type.HasElementType)
        {
            return type.GetElementType() is { } element && ReachesEntityData(element, index);
        }

        if (type != typeof(string)
            && typeof(System.Collections.IEnumerable).IsAssignableFrom(type)
            && !(type.IsGenericType && TransparentCollections.Contains(type.GetGenericTypeDefinition())))
        {
            return true;
        }

        return type.IsGenericType && type.GenericTypeArguments.Any(argument => ReachesEntityData(argument, index));
    }
}

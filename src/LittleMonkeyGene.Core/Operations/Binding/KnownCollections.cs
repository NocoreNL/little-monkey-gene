namespace LittleMonkeyGene;

/// <summary>
/// The collection types whose type arguments are all their elements are made of: the shapes an operation's value
/// result or a record member can take as a list, and the shapes <see cref="EntityCarriage"/> looks through. Used at
/// model build only.
/// </summary>
internal static class KnownCollections
{
    // Sequences of one element type.
    private static readonly HashSet<Type> Sequences =
    [
        typeof(IEnumerable<>), typeof(IReadOnlyCollection<>), typeof(IReadOnlyList<>), typeof(ICollection<>), typeof(IList<>),
        typeof(List<>), typeof(HashSet<>), typeof(IReadOnlySet<>), typeof(ISet<>),
    ];

    // Collections of keys and values, which are not lists of one element type.
    private static readonly HashSet<Type> Maps =
    [
        typeof(IReadOnlyDictionary<,>), typeof(IDictionary<,>), typeof(Dictionary<,>), typeof(KeyValuePair<,>),
    ];

    /// <summary>
    /// Tells whether a type is a known generic collection, a sequence or a map, made of its type arguments only.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> for a known collection.</returns>
    internal static bool IsKnown(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.IsGenericType && (Sequences.Contains(type.GetGenericTypeDefinition()) || Maps.Contains(type.GetGenericTypeDefinition()));
    }

    /// <summary>
    /// Gives the element type of a list: a one-dimensional array or a known sequence of one element type. A caller that
    /// treats <c>byte[]</c> as a scalar checks for it first.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The element type, possibly <see cref="Nullable{T}"/>, or <see langword="null"/> when the type is not a list.</returns>
    internal static Type? ElementOf(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsArray)
        {
            return type.GetArrayRank() == 1 ? type.GetElementType() : null;
        }

        return type.IsGenericType && Sequences.Contains(type.GetGenericTypeDefinition()) ? type.GetGenericArguments()[0] : null;
    }
}

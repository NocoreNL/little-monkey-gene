using System.Linq.Expressions;
using System.Reflection;

namespace LittleMonkeyGene;

/// <summary>
/// What a request selected of one entity type, protocol-neutral: the scalar properties and, per navigation, what it
/// selected of the related entity. Core turns a selection into one guarded projection
/// (<see cref="ProjectionBuilder"/>); the adapter never writes a projection lambda itself.
/// </summary>
internal sealed class EntitySelection
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EntitySelection"/> class.
    /// </summary>
    /// <param name="create">The parameterless constructor call of the entity type, from a compiler-written <c>() =&gt; new T()</c>.</param>
    /// <param name="members">The selected scalar properties, each a compiler-written <c>e =&gt; e.Property</c> over the entity type.</param>
    /// <param name="navigations">The selected navigations, each with the selection of its related entity.</param>
    /// <param name="readsTokens">
    /// Whether the projection reads the concurrency tokens of each entity of this selection and attaches them to it in
    /// <see cref="TokenTable"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The constructor call takes arguments; a member is not a settable property read on its own parameter of the
    /// entity type; or a navigation is selected twice.
    /// </exception>
    internal EntitySelection(NewExpression create, IReadOnlyList<LambdaExpression> members, IReadOnlyList<NavigationSelection> navigations, bool readsTokens = false)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(navigations);
        if (create.Arguments.Count > 0)
        {
            throw new ArgumentException($"'{create}' must call the parameterless constructor of {create.Type.Name}.", nameof(create));
        }

        EntityType = create.Type;
        foreach (var member in members)
        {
            if (member is not { Parameters: [var parameter], Body: MemberExpression { Member: PropertyInfo property } read }
                || read.Expression != parameter
                || parameter.Type != EntityType
                || property.SetMethod is null)
            {
                throw new ArgumentException(
                    $"'{member}' must read one settable property of {EntityType.Name} on its parameter.", nameof(members));
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var navigation in navigations)
        {
            ArgumentNullException.ThrowIfNull(navigation, nameof(navigations));
            ArgumentException.ThrowIfNullOrEmpty(navigation.Name, nameof(navigations));
            ArgumentNullException.ThrowIfNull(navigation.Child, nameof(navigations));
            if (!names.Add(navigation.Name))
            {
                throw new ArgumentException($"The navigation {EntityType.Name}.{navigation.Name} is selected twice.", nameof(navigations));
            }
        }

        Create = create;
        Members = members;
        Navigations = navigations;
        ReadsTokens = readsTokens;
        Depth = navigations.Count == 0 ? 0 : 1 + navigations.Max(n => n.Child.Depth);
    }

    /// <summary>
    /// Gets the entity type the selection describes.
    /// </summary>
    internal Type EntityType { get; }

    /// <summary>
    /// Gets the parameterless constructor call of the entity type.
    /// </summary>
    internal NewExpression Create { get; }

    /// <summary>
    /// Gets the selected scalar properties, each <c>e =&gt; e.Property</c>.
    /// </summary>
    internal IReadOnlyList<LambdaExpression> Members { get; }

    /// <summary>
    /// Gets the selected navigations.
    /// </summary>
    internal IReadOnlyList<NavigationSelection> Navigations { get; }

    /// <summary>
    /// Gets a value indicating whether the projection reads the concurrency tokens of each entity of this selection
    /// and attaches them to it in <see cref="TokenTable"/>.
    /// </summary>
    internal bool ReadsTokens { get; }

    /// <summary>
    /// Gets the number of navigation hops on the longest path below this selection; 0 without navigations.
    /// </summary>
    internal int Depth { get; }

    /// <summary>
    /// Finds the first navigation path of a selection that is longer than a limit, for an error that names it.
    /// </summary>
    /// <param name="selection">The selection.</param>
    /// <param name="maxDepth">The largest number of navigation hops allowed.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDepth"/> is negative.</exception>
    /// <returns>
    /// The first path of <paramref name="maxDepth"/> + 1 hops, of registered navigation names as they are
    /// (<c>Orders/Customer/Address</c>); <see langword="null"/> when the selection is within the limit.
    /// </returns>
    internal static string? PathDeeperThan(EntitySelection selection, int maxDepth)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        if (selection.Depth <= maxDepth)
        {
            return null;
        }

        var path = new List<string>();
        for (var current = selection; path.Count <= maxDepth;)
        {
            // Following a deepest navigation always reaches a path over the limit.
            var next = current.Navigations.First(n => n.Child.Depth == current.Depth - 1);
            path.Add(next.Name);
            current = next.Child;
        }

        return string.Join('/', path);
    }
}

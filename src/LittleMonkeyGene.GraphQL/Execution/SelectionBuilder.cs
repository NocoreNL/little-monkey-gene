using HotChocolate.Execution.Processing;
using HotChocolate.Resolvers;
using HotChocolate.Types;

namespace LittleMonkeyGene;

/// <summary>
/// Turns what a root field selected into Core's protocol-neutral <see cref="EntitySelection"/>, from Hot Chocolate's
/// compiled operation, in which fragments, aliases of scalars and <c>@skip</c> / <c>@include</c> are already applied.
/// Every member and navigation is resolved through the schema model, so nothing the schema left out is loaded.
/// </summary>
internal static class SelectionBuilder
{
    /// <summary>
    /// The field of a connection that lists its entities.
    /// </summary>
    internal const string Nodes = "nodes";

    /// <summary>
    /// The field of a connection that lists its edges.
    /// </summary>
    internal const string Edges = "edges";

    /// <summary>
    /// The field of an edge that holds its entity.
    /// </summary>
    internal const string Node = "node";

    /// <summary>
    /// Builds the selection of a root field: of the entity itself for a lookup, of <c>nodes</c> and
    /// <c>edges { node }</c> merged for a connection. Two selections of one navigation (aliases, fragments) merge into
    /// one, and the key properties are always selected, at every level. A level reads the concurrency tokens of its
    /// entities when any of its selections names <c>concurrencyToken</c>.
    /// </summary>
    /// <param name="entity">The entity type of the field.</param>
    /// <param name="selection">The root field's selection.</param>
    /// <param name="context">The root field's resolver context.</param>
    /// <param name="maxDepth">The most navigation hops allowed below the root field.</param>
    /// <param name="members">
    /// Properties of the root entity to load whether selected or not, such as the columns a cursor is made of.
    /// </param>
    /// <returns>The selection.</returns>
    /// <exception cref="GraphQLBadRequestException">
    /// The selection makes more than <paramref name="maxDepth"/> hops; the message names the path in field names.
    /// </exception>
    internal static EntitySelection Build(
        GraphQLSchemaModel.Entity entity,
        Selection selection,
        IResolverContext context,
        int maxDepth,
        IEnumerable<GraphQLSchemaModel.Scalar>? members = null)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDepth);
        var roots = new List<Selection>();
        var type = (ObjectType)selection.Type.NamedType();
        if (type.Name == entity.TypeName)
        {
            roots.Add(selection);
        }
        else
        {
            foreach (var child in context.GetSelections(type, selection))
            {
                if (child.Field.Name == Nodes)
                {
                    roots.Add(child);
                }
                else if (child.Field.Name == Edges)
                {
                    foreach (var edgeChild in context.GetSelections((ObjectType)child.Type.NamedType(), child))
                    {
                        if (edgeChild.Field.Name == Node)
                        {
                            roots.Add(edgeChild);
                        }
                    }
                }
            }
        }

        // Collected one hop beyond the limit at most, which is enough to name a path that is too deep.
        var result = Collect(entity, roots, context, maxDepth + 1, members ?? []);
        if (EntitySelection.PathDeeperThan(result, maxDepth) is { } path)
        {
            throw new GraphQLBadRequestException(
                $"Selection too deep at {selection.Field.Name}/{FieldPath(entity, path)} (maximum {maxDepth}).");
        }

        return result;
    }

    /// <summary>
    /// Tells whether a field selects a field of its type, after fragments and <c>@skip</c> / <c>@include</c>.
    /// </summary>
    /// <param name="selection">The field's selection.</param>
    /// <param name="context">The field's resolver context.</param>
    /// <param name="field">The name of the field of the field's type.</param>
    /// <returns>Whether the field is selected.</returns>
    internal static bool Selects(Selection selection, IResolverContext context, string field)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var child in context.GetSelections((ObjectType)selection.Type.NamedType(), selection))
        {
            if (child.Field.Name == field)
            {
                return true;
            }
        }

        return false;
    }

    private static EntitySelection Collect(
        GraphQLSchemaModel.Entity entity,
        List<Selection> selections,
        IResolverContext context,
        int hopsLeft,
        IEnumerable<GraphQLSchemaModel.Scalar> required)
    {
        // The keys first and always, then the required ones, then every other selected property, each once.
        var members = new List<GraphQLSchemaModel.Scalar>(entity.Keys);
        foreach (var member in required)
        {
            if (!members.Contains(member))
            {
                members.Add(member);
            }
        }

        var navigations = new List<(GraphQLSchemaModel.Navigation Navigation, List<Selection> Selections)>();
        var readsTokens = false;
        foreach (var selection in selections)
        {
            foreach (var child in context.GetSelections((ObjectType)selection.Type.NamedType(), selection))
            {
                var field = child.Field.Name;

                // Any number of aliases, at the root or under nodes and edges, read the level's tokens once.
                if (entity.HasConcurrency && field == GraphQLNames.ConcurrencyToken)
                {
                    readsTokens = true;
                }
                else if (entity.ScalarByField(field) is { } scalar)
                {
                    if (!members.Contains(scalar))
                    {
                        members.Add(scalar);
                    }
                }
                else if (hopsLeft > 0 && entity.NavigationByField(field) is { } navigation)
                {
                    // Aliases of one navigation load it once: nested lists take no arguments, so they cannot differ.
                    var index = navigations.FindIndex(n => n.Navigation == navigation);
                    if (index < 0)
                    {
                        navigations.Add((navigation, [child]));
                    }
                    else
                    {
                        navigations[index].Selections.Add(child);
                    }
                }

                // Anything else (__typename, a field the host added) reads only what is loaded.
            }
        }

        return new EntitySelection(
            entity.Set.CreateExpression!,
            [.. members.Select(m => m.Descriptor.Template)],
            [.. navigations.Select(n => new NavigationSelection(n.Navigation.Name, Collect(n.Navigation.Target, n.Selections, context, hopsLeft - 1, [])))],
            readsTokens);
    }

    /// <summary>
    /// Maps a path of registered navigation names to the field names of the schema.
    /// </summary>
    private static string FieldPath(GraphQLSchemaModel.Entity entity, string path)
    {
        var fields = new List<string>();
        foreach (var name in path.Split('/'))
        {
            var navigation = entity.NavigationByClrName(name)
                ?? throw new InvalidOperationException($"Entity type {entity.TypeName} has no navigation '{name}'.");
            fields.Add(navigation.FieldName);
            entity = navigation.Target;
        }

        return string.Join('/', fields);
    }
}

using System.Diagnostics.CodeAnalysis;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Turns ODataLib's <see cref="SelectExpandClause"/> into an <see cref="ExpandTree"/>: Core's
/// <see cref="EntitySelection"/>, which the projection reads through the hook pipeline, so that the filters of every
/// expanded type apply at its place, and the <see cref="ExpandLevel"/> tree the writer writes. Each level selects the
/// properties its <c>$select</c> names and the key, and reads the concurrency tokens of a type that has them. The child
/// type of each navigation is closed through the descriptor visitors, so nothing is made generic at run time.
/// </summary>
internal static class ExpandTranslator
{
    /// <summary>
    /// Translates the select and expand clause of a request.
    /// </summary>
    /// <typeparam name="T">The entity type of the top level.</typeparam>
    /// <param name="schema">The schema the clause was parsed against.</param>
    /// <param name="options">The limits and defaults of the endpoint.</param>
    /// <param name="set">The descriptor of the top-level entity type.</param>
    /// <param name="edmSet">The EDM set the top-level entities belong to.</param>
    /// <param name="clause">The parsed <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="limitInDatabase">Whether every expanded collection is limited in the database, rather than some in memory.</param>
    /// <param name="budget">The navigations the request's filters may still use.</param>
    /// <returns>The tree.</returns>
    /// <exception cref="ODataRequestException">The clause asks for something that cannot be expanded.</exception>
    internal static ExpandTree Translate<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataSchema schema,
        ODataOptions options,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        SelectExpandClause clause,
        bool limitInDatabase,
        FilterBudget budget)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(edmSet);
        ArgumentNullException.ThrowIfNull(clause);
        ArgumentNullException.ThrowIfNull(budget);
        var (selection, root) = Level(schema, set, edmSet, clause);
        return new ExpandTree(selection, root);
    }

    /// <summary>
    /// Translates one level: its properties, its tokens and, through the navigation visitor, each expanded navigation.
    /// </summary>
    private static (EntitySelection Selection, ExpandLevel Level) Level<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        ODataSchema schema,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        SelectExpandClause? clause)
        where T : class
    {
        var create = set.CreateExpression
            ?? throw ODataRequestException.BadRequest(
                $"$expand: {typeof(T).Name} cannot be expanded: it has no constructor without parameters that the generated code can call.");
        var properties = ODataQueryOptions.Selection(schema, set, edmSet.EntityType, clause);
        foreach (var property in properties)
        {
            if (!property.CanProject)
            {
                throw ODataRequestException.BadRequest(
                    $"$expand: {typeof(T).Name}.{property.Name} has no setter, so it cannot be read in an expansion; leave it out with $select.");
            }
        }

        var navigations = new List<NavigationSelection>();
        var branches = new List<ExpandBranch>();
        foreach (var item in clause?.SelectedItems.OfType<ExpandedNavigationSelectItem>() ?? [])
        {
            if (item.PathToNavigationProperty is not { Count: 1, FirstSegment: NavigationPropertySegment segment })
            {
                throw ODataRequestException.BadRequest(
                    $"$expand: '{string.Join('/', item.PathToNavigationProperty.Select(s => s.Identifier))}' is not supported; expand a navigation by its name.");
            }

            var name = segment.NavigationProperty.Name;
            var navigation = schema.Navigation(set, name) as ODataNavigation<T>
                ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is in the EDM model but has no descriptor.");
            var target = item.NavigationSource as IEdmEntitySetBase
                ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is not bound to an entity set.");
            var branch = navigation.Accept(new BranchBuilder<T>(schema, target, item));
            navigations.Add(branch.Selection);
            branches.Add(branch);
        }

        var versioned = schema.HasConcurrency(set);
        return (
            new EntitySelection(create, [.. properties.Select(p => p.Template)], navigations, versioned),
            new ExpandLevel(set, edmSet, [.. properties.Select(p => new WritableProperty(p.Name, p.GetBoxed))], branches, versioned));
    }

    /// <summary>
    /// Translates an expanded navigation at its child type.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    private sealed class BranchBuilder<TParent>(ODataSchema schema, IEdmEntitySetBase edmSet, ExpandedNavigationSelectItem item)
        : IODataNavigationVisitor<TParent, ExpandBranch>
        where TParent : class
    {
        public ExpandBranch VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataReference<TParent, TChild> reference)
            where TChild : class
            => Branch<TChild>(reference.Name, isCollection: false);

        public ExpandBranch VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataCollection<TParent, TChild> collection)
            where TChild : class
            => Branch<TChild>(collection.Name, isCollection: true);

        private ExpandBranch Branch<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(string name, bool isCollection)
            where TChild : class
        {
            var set = schema.FindSet(typeof(TChild)) as ODataEntitySet<TChild>
                ?? throw new InvalidOperationException($"{typeof(TChild).Name} has no entity set.");
            var (selection, level) = Level(schema, set, edmSet, item.SelectAndExpand);
            return new ExpandBranch(name, isCollection, level, new NavigationSelection(name, selection), item, int.MaxValue);
        }
    }
}

using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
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
    /// Tells whether expanded collections that need <c>APPLY</c> or <c>LATERAL</c> are limited in the database: as
    /// <see cref="ODataOptions.LimitNestedCollectionsInDatabase"/> says where it is set, and otherwise exactly when
    /// the provider is one of <see cref="ODataOptions.LateralJoinProviders"/>; an unknown provider is limited in memory.
    /// </summary>
    /// <param name="options">The limits and defaults of the endpoint.</param>
    /// <param name="providerName">The EF Core provider's name, <c>DbContext.Database.ProviderName</c>, or <see langword="null"/> when it is not known.</param>
    /// <returns><see langword="true"/> when the database limits them, <see langword="false"/> when the writer does.</returns>
    internal static bool LimitsInDatabase(ODataOptions options, string? providerName)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.LimitNestedCollectionsInDatabase ?? IsLateralJoinProvider(options, providerName);
    }

    /// <summary>
    /// Tells whether a provider is one of <see cref="ODataOptions.LateralJoinProviders"/>; an unknown one is not.
    /// </summary>
    /// <param name="options">The limits and defaults of the endpoint.</param>
    /// <param name="providerName">The EF Core provider's name, or <see langword="null"/> when it is not known.</param>
    /// <returns><see langword="true"/> when the provider is listed.</returns>
    internal static bool IsLateralJoinProvider(ODataOptions options, string? providerName)
    {
        ArgumentNullException.ThrowIfNull(options);
        return providerName is not null && options.LateralJoinProviders.Contains(providerName);
    }

    /// <summary>
    /// Translates the select and expand clause of a request.
    /// </summary>
    /// <typeparam name="T">The entity type of the top level.</typeparam>
    /// <param name="schema">The schema the clause was parsed against.</param>
    /// <param name="options">The limits and defaults of the endpoint.</param>
    /// <param name="set">The descriptor of the top-level entity type.</param>
    /// <param name="edmSet">The EDM set the top-level entities belong to.</param>
    /// <param name="clause">The parsed <c>$select</c> and <c>$expand</c>.</param>
    /// <param name="limitInDatabase">Whether every expanded collection is limited in the database (<see cref="LimitsInDatabase(ODataOptions, string)"/>), rather than those with a navigation below it in memory.</param>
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
        var (selection, root) = Level(new Context(schema, options, budget, limitInDatabase), set, edmSet, clause, depth: 0, path: string.Empty);
        return new ExpandTree(selection, root);
    }

    /// <summary>
    /// Refuses the parts of an expansion that are not supported, which are items of the clause other than a navigation
    /// to expand, and options a navigation carries that the adapter does not apply.
    /// </summary>
    private static void CheckItems(SelectExpandClause clause)
    {
        foreach (var item in clause.SelectedItems)
        {
            switch (item)
            {
                case ExpandedNavigationSelectItem expanded:
                    CheckOptions(expanded);
                    break;
                case ExpandedCountSelectItem count:
                    throw ODataRequestException.BadRequest($"$expand: '{PathText(count.PathToNavigationProperty)}/$count' is not supported; use $count inside the expansion's options.");
                case ExpandedReferenceSelectItem reference:
                    throw ODataRequestException.BadRequest($"$expand: '{PathText(reference.PathToNavigationProperty)}/$ref' is not supported; expand the navigation itself.");
            }
        }
    }

    private static void CheckOptions(ExpandedNavigationSelectItem item)
    {
        var name = PathText(item.PathToNavigationProperty);

        // A backstop: ExpandText refuses $levels in the text of a GET before parsing, and a write refuses $expand as a
        // whole, so no request reaches this today. It stays so that a new way into the translator cannot expand one
        // level where $levels asked for more and answer as if it had.
        if (item.LevelsOption is not null)
        {
            throw ODataRequestException.BadRequest($"$expand: $levels on '{name}' is not supported; name each navigation to expand.");
        }

        var refused = item switch
        {
            { SearchOption: not null } => "$search",
            { ComputeOption: not null } => "$compute",
            { ApplyOption: not null } => "$apply",
            _ => null,
        };
        if (refused is not null)
        {
            throw ODataRequestException.BadRequest($"$expand: {refused} on '{name}' is not supported.");
        }
    }

    private static bool HasCollectionOptions(ExpandedNavigationSelectItem item)
        => item.FilterOption is not null
            || item.OrderByOption is not null
            || item.TopOption is not null
            || item.SkipOption is not null
            || item.CountOption is not null;

    /// <summary>
    /// Gives the page of an expanded collection: <see cref="ODataOptions.ExpandPageSize"/>, never more than
    /// <see cref="ODataOptions.PageSize"/>, nor than the expansion's own <c>$top</c>.
    /// </summary>
    private static int PageSize(ODataOptions options, int? top)
        => Math.Min(Math.Min(options.ExpandPageSize, options.PageSize), top ?? int.MaxValue);

    private static int? Clamp(long? value) => value is { } number ? (int)Math.Min(number, int.MaxValue) : null;

    private static string PathText(ODataPath path) => string.Join('/', path.Select(segment => segment.Identifier));

    /// <summary>
    /// Translates one level: its properties, its tokens and, through the navigation visitor, each expanded navigation.
    /// The depth and the number of expansions are checked as the walk goes, before a navigation is translated, so a
    /// clause that is too deep or too wide is refused without being walked to its end.
    /// </summary>
    private static (EntitySelection Selection, ExpandLevel Level) Level<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        Context context,
        ODataEntitySet<T> set,
        IEdmEntitySetBase edmSet,
        SelectExpandClause? clause,
        int depth,
        string path)
        where T : class
    {
        var schema = context.Schema;
        if (clause is not null)
        {
            CheckItems(clause);
        }

        var create = set.CreateExpression
            ?? throw ODataRequestException.BadRequest(
                $"$expand: {typeof(T).Name} cannot be expanded: it has no constructor without parameters that the generated code can call.");
        var properties = ODataQueryOptions.Selection(schema, set, edmSet.EntityType, clause);

        // The key is always selected, so leaving it out with $select is no way around a key the projection cannot set.
        foreach (var key in edmSet.EntityType.Key())
        {
            if (properties.FirstOrDefault(p => p.Name == key.Name) is { CanProject: false } property)
            {
                throw ODataRequestException.BadRequest(
                    $"$expand: {typeof(T).Name} cannot be expanded: its key {typeof(T).Name}.{property.Name} has no setter, so it cannot be projected.");
            }
        }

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
                    item.PathToNavigationProperty.Any(s => s is TypeSegment)
                        ? $"$expand: '{PathText(item.PathToNavigationProperty)}' is a type cast, which is not supported; expand the navigation without it."
                        : $"$expand: '{PathText(item.PathToNavigationProperty)}' is not supported; expand a navigation by its name.");
            }

            var name = segment.NavigationProperty.Name;
            var navigation = schema.Navigation(set, name) as ODataNavigation<T>
                ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is in the EDM model but has no descriptor.");
            var target = item.NavigationSource as IEdmEntitySetBase
                ?? throw new InvalidOperationException($"The navigation '{name}' of '{set.Name}' is not bound to an entity set.");

            var branchPath = path.Length == 0 ? navigation.Name : $"{path}/{navigation.Name}";
            if (depth + 1 > context.Options.MaxExpandDepth)
            {
                throw ODataRequestException.BadRequest(
                    $"$expand: the expansion '{branchPath}' is more than {context.Options.MaxExpandDepth} navigations deep (ODataOptions.MaxExpandDepth).");
            }

            if (++context.Expansions > context.Options.MaxExpandCount)
            {
                throw ODataRequestException.BadRequest(
                    $"$expand: the request expands more than {context.Options.MaxExpandCount} navigations in all (ODataOptions.MaxExpandCount).");
            }

            // Asked of Core's registration at startup, the template the projection reads, so the two cannot disagree.
            if (schema.ProjectionProblem(set, name) is { } problem)
            {
                throw ODataRequestException.BadRequest($"$expand: {typeof(T).Name}.{name} cannot be expanded: {problem}.");
            }

            var branch = navigation.Accept(new BranchBuilder<T>(context, target, item, depth + 1, branchPath));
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
    private sealed class BranchBuilder<TParent>(Context context, IEdmEntitySetBase edmSet, ExpandedNavigationSelectItem item, int depth, string path)
        : IODataNavigationVisitor<TParent, ExpandBranch>
        where TParent : class
    {
        public ExpandBranch VisitReference<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataReference<TParent, TChild> reference)
            where TChild : class
            => Branch<TChild>(reference, isCollection: false);

        public ExpandBranch VisitCollection<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataCollection<TParent, TChild> collection)
            where TChild : class
            => Branch<TChild>(collection, isCollection: true);

        private ExpandBranch Branch<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(ODataNavigation<TParent> descriptor, bool isCollection)
            where TChild : class
        {
            var name = descriptor.Name;
            var set = context.Schema.FindSet(typeof(TChild)) as ODataEntitySet<TChild>
                ?? throw new InvalidOperationException($"{typeof(TChild).Name} has no entity set.");
            if (!isCollection && HasCollectionOptions(item))
            {
                throw ODataRequestException.BadRequest(
                    $"$expand: '{name}' is a single entity; nested $filter, $orderby, $top, $skip and $count apply to collections.");
            }

            var predicate = item.FilterOption is { } filter ? CheckFilter(filter, set) : null;
            var (selection, level) = Level(context, set, edmSet, item.SelectAndExpand, depth, path);

            // A collection reads one more than its page, to learn whether a next link follows; a reference is not paged.
            var pageSize = isCollection ? PageSize(context.Options, Clamp(item.TopOption)) : int.MaxValue;
            var navigation = new NavigationSelection(name, selection)
            {
                Filter = predicate,
                Ordering = item.OrderByOption is { } order ? OrderByTranslator.Keys(context.Schema, set, order) : [],
                Skip = Clamp(item.SkipOption),
                Take = isCollection ? pageSize + 1 : null,
                Count = item.CountOption == true,
            };
            navigation = navigation with { LimitInDatabase = context.LimitInDatabase || !ProjectionBuilder.NeedsLateralJoin(navigation) };
            return new ExpandBranch(name, isCollection, level, navigation, item, pageSize, descriptor.GetBoxed);
        }

        /// <summary>
        /// Checks a nested filter against the limits and the grammar of every filter, spends its navigations from the
        /// request's budget, and gives the predicate for Core to combine with the hook filters of the child type.
        /// </summary>
        private Expression<Func<TChild, bool>> CheckFilter<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild>(FilterClause filter, ODataEntitySet<TChild> set)
            where TChild : class
        {
            if (FilterDepth.Of(filter.Expression) > context.Options.MaxFilterDepth)
            {
                throw ODataRequestException.BadRequest($"The $filter is nested deeper than {context.Options.MaxFilterDepth} levels.");
            }

            return FilterTranslator.Translate(filter, set, context.Schema, context.Options.MaxFilterNodeCount, context.Budget, nested: true);
        }
    }

    /// <summary>
    /// What a translation needs at every level.
    /// </summary>
    private sealed record Context(ODataSchema Schema, ODataOptions Options, FilterBudget Budget, bool LimitInDatabase)
    {
        /// <summary>
        /// Gets or sets the navigations expanded so far in the request, which the walk counts against <see cref="ODataOptions.MaxExpandCount"/>.
        /// </summary>
        public int Expansions { get; set; }
    }
}

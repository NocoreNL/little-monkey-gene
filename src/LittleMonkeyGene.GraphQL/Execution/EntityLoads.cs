using System.Collections;

namespace LittleMonkeyGene;

/// <summary>
/// What the fields that load entities share: their load within the request's <see cref="EntityBudget"/> and the
/// field's cap, the count of what they loaded at every level, and the limit of the nested lists the database reads.
/// </summary>
internal static class EntityLoads
{
    /// <summary>
    /// Runs a field's load within the request's entities, as <see cref="EntityBudget.LoadAsync{TResult}"/> does: it
    /// reserves <paramref name="wanted"/> before the load, counts what the field loaded with
    /// <see cref="CountEntities"/> for <paramref name="entity"/> and <paramref name="selection"/>, and checks what it
    /// answers against <see cref="GraphQLOptions.MaxEntitiesPerField"/>. The caller runs it through
    /// <see cref="OperationGate"/>.
    /// </summary>
    /// <typeparam name="TResult">The type of the load's result.</typeparam>
    /// <param name="state">The request's state, whose entities the load is charged to.</param>
    /// <param name="schema">The schema model, whose options apply.</param>
    /// <param name="entity">The field's entity type.</param>
    /// <param name="selection">What the field loads of each entity.</param>
    /// <param name="wanted">The entities to reserve: one more than a page, or one.</param>
    /// <param name="load">
    /// Loads, giving the result, the entities the field answers (none when it failed) and those it loaded beyond them
    /// (the look-ahead row of a page).
    /// </param>
    /// <returns>The load's result.</returns>
    /// <exception cref="GraphQLBadRequestException">A cap was reached.</exception>
    internal static Task<TResult> LoadAsync<TResult>(
        GraphQLRequestState state,
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        EntitySelection selection,
        int wanted,
        Func<Task<(TResult Result, IReadOnlyList<object> Answered, IReadOnlyList<object> Extra)>> load)
        => state.Entities.LoadAsync(
            wanted,
            items => CountEntities(entity, selection, items),
            schema.Options.MaxEntitiesPerField,
            load);

    /// <summary>
    /// Counts the entities a field loaded, at every level. The field's cap is checked against the count by
    /// <see cref="EntityBudget"/>.
    /// </summary>
    /// <param name="entity">The field's entity type.</param>
    /// <param name="selection">What the field loaded of each entity.</param>
    /// <param name="items">The entities the field loaded.</param>
    /// <returns>The number of entities.</returns>
    internal static int CountEntities(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable<object> items)
    {
        var count = 0;
        Count(entity, selection, items, ref count);
        return count;
    }

    /// <summary>
    /// Gives the most elements the database reads of each nested list, per parent, when the schema limits nested lists
    /// in the database: one more than <see cref="GraphQLOptions.MaxEntitiesPerField"/>, so that a list cut there is
    /// always over the field's cap (it and its parent are more than the cap) and the field is refused instead of
    /// answered truncated. <see langword="null"/> when the provider cannot limit them in one statement, and nested
    /// lists are loaded in full and counted afterwards.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <returns>The limit, or <see langword="null"/>.</returns>
    internal static int? CollectionLimit(GraphQLSchemaModel schema)
        => schema.LimitsNestedCollectionsInDatabase
            ? (schema.Options.MaxEntitiesPerField == int.MaxValue ? int.MaxValue : schema.Options.MaxEntitiesPerField + 1)
            : null;

    private static void Count(GraphQLSchemaModel.Entity entity, EntitySelection selection, IEnumerable items, ref int count)
    {
        var navigations = selection.Navigations
            .Select(selected => (Selected: selected, Navigation: entity.NavigationByClrName(selected.Name) ?? throw new InvalidOperationException($"Entity type {entity.TypeName} has no navigation '{selected.Name}'.")))
            .ToList();
        foreach (var item in items)
        {
            count++;
            foreach (var (selected, navigation) in navigations)
            {
                switch (navigation.Descriptor.GetValue(item))
                {
                    case null:
                        break;
                    case IEnumerable children when navigation.IsCollection:
                        Count(navigation.Target, selected.Child, children, ref count);
                        break;
                    case { } child:
                        Count(navigation.Target, selected.Child, new[] { child }, ref count);
                        break;
                }
            }
        }
    }
}

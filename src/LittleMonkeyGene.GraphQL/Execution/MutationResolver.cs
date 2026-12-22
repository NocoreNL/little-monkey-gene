using HotChocolate.Language;
using HotChocolate.Resolvers;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of the three mutations of an entity type: <c>create{Entity}(input:)</c>, <c>update{Entity}(input:)</c>
/// and <c>delete{Entity}(input:)</c>. Each reads and converts everything its input holds before it fetches the request's
/// caller, then writes as one operation of the caller, through <see cref="OperationGate"/>, so that the hooks, the
/// filters, the item-only rule and the core's transaction apply; what stops the write is one error on the mutation
/// field. A hidden entity and a missing key answer the same, whatever token was sent. Once an insert or an update has
/// committed, the mutation field never fails: the payload (<see cref="MutationPayloads"/>) holds the entity's key, and
/// its entity field re-reads the entity (null when an update moved it out of the caller's sight); a failed mutation
/// would invite a retry, and a retried insert would insert a duplicate. A delete's payload gives the key the input
/// named, converted to the key properties' types.
/// </summary>
internal static class MutationResolver
{
    /// <summary>
    /// Gives the resolver of an insert mutation, which answers a <see cref="MutationPayloads.Payload"/>.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to insert, which <see cref="GraphQLSchemaModel.Entity.CanInsert"/>.</param>
    /// <returns>The resolver, for <see cref="FieldResolution.Root"/>.</returns>
    internal static RootResolver Insert(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)
        => Resolve(schema, entity, MutationKind.Insert);

    /// <summary>
    /// Gives the resolver of an update mutation, which answers a <see cref="MutationPayloads.Payload"/>. A field left out
    /// of the input is a property the update does not change.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to update, which <see cref="GraphQLSchemaModel.Entity.CanUpdate"/>.</param>
    /// <returns>The resolver, for <see cref="FieldResolution.Root"/>.</returns>
    internal static RootResolver Update(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)
        => Resolve(schema, entity, MutationKind.Update);

    /// <summary>
    /// Gives the resolver of a delete mutation, which answers a <see cref="MutationPayloads.Payload"/> with the key the
    /// input named. The payload has no entity field, so there is no selection to check.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to delete from.</param>
    /// <returns>The resolver, for <see cref="FieldResolution.Root"/>.</returns>
    internal static RootResolver Delete(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity)
        => Resolve(schema, entity, MutationKind.Delete);

    /// <summary>
    /// Gives the resolver of one mutation. Everything that can be refused without the database is refused before the
    /// caller is fetched, so that nothing is written: the depth of what the payload's entity field selects (an insert's
    /// or an update's; a delete's payload has no entity field), the input
    /// object, the key, the values, the token, and the conversion of the values and the key to the properties' types.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <param name="entity">The entity type of the mutation.</param>
    /// <param name="kind">The mutation.</param>
    /// <returns>The resolver.</returns>
    private static RootResolver Resolve(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, MutationKind kind)
        => async (context, state) =>
        {
            if (kind != MutationKind.Delete)
            {
                MutationPayloads.CheckSelection(schema, entity, context);
            }

            var input = MutationInputs.Object(context.ArgumentLiteral<IValueNode>(MutationInputs.Argument), entity.InputTypeName(kind));
            IReadOnlyList<(EntityProperty Property, object? Value)> key = kind == MutationKind.Insert
                ? []
                : MutationInputs.Key(entity, MutationInputs.Field(input), MutationInputs.KeyFieldRequired(entity));
            var values = kind switch
            {
                MutationKind.Insert => MutationInputs.InsertValues(entity, input),
                MutationKind.Update => MutationInputs.Values(entity, input),
                _ => [],
            };

            // Only an entity type with concurrency has the field; the core refuses a token for any other.
            var expected = kind != MutationKind.Insert && entity.HasConcurrency ? MutationInputs.Token(input) : null;

            // Converted before the caller is fetched and outside the operation's lock, so that a value that does not fit
            // its property is refused before anything else is asked of the request.
            var item = kind == MutationKind.Insert ? entity.Set.CreateItem(values) : null;
            var changes = kind == MutationKind.Update ? Changes(values) : null;
            var packed = kind == MutationKind.Insert ? null : EntityKeys.Pack(key, entity.Set.Name);

            var caller = state.Caller(context.Path);
            switch (kind)
            {
                case MutationKind.Insert:
                    var inserted = await OperationGate.RequireAsync(
                        context,
                        state,
                        () => entity.Set.InsertAsync(caller, item!, context.RequestAborted)).ConfigureAwait(false);
                    return MutationPayloads.Of(entity, inserted);
                case MutationKind.Update:
                    var updated = await OperationGate.RequireAsync(
                        context,
                        state,
                        () => entity.Set.UpdateAsync(caller, packed!, changes!, expected, context.RequestAborted)).ConfigureAwait(false);
                    return MutationPayloads.Of(entity, updated.Item);
                default:
                    await OperationGate.RequireAsync(
                        context,
                        state,
                        () => entity.Set.DeleteAsync(caller, packed!, expected, context.RequestAborted)).ConfigureAwait(false);
                    return new MutationPayloads.Payload([.. key.Select(k => k.Value)]);
            }
        };

    /// <summary>
    /// Turns the input's values into the changes of the update, each converted to its property's type.
    /// </summary>
    /// <param name="values">Update input properties, from the schema model, with their values as <see cref="MutationInputs.Values"/> gives them.</param>
    /// <returns>The changes, one per value, in the order given.</returns>
    /// <exception cref="GraphQLBadRequestException">A value does not fit its property.</exception>
    private static List<PropertyChange> Changes(IReadOnlyList<(EntityProperty Property, object? Value)> values)
    {
        var changes = new List<PropertyChange>(values.Count);
        foreach (var (property, value) in values)
        {
            changes.Add(new PropertyChange([property.Name], property.ClrValue(value)));
        }

        return changes;
    }
}

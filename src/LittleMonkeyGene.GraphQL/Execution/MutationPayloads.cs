using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What the payloads of the insert, update and delete mutations share: the check of the payload's selection before
/// anything is written, the key fields, read from the <see cref="Payload"/> the mutation answers, and the entity field
/// of an insert's or an update's payload, which re-reads the entity by key as one more operation, through the read
/// pipeline, so that it holds only what the caller may see. Any failure of the re-read is one error on that field
/// alone, which is then null; the mutation itself has committed and never fails.
/// </summary>
internal static class MutationPayloads
{
    /// <summary>
    /// Checks what the payload's entity field selects, so that a selection too deep is refused before anything is
    /// written; the re-read builds the same selection again.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply.</param>
    /// <param name="entity">The mutation's entity type.</param>
    /// <param name="context">The mutation field's resolver context.</param>
    /// <exception cref="GraphQLBadRequestException">The selection is too deep.</exception>
    internal static void CheckSelection(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, IResolverContext context)
    {
        var payload = (ObjectType)context.Selection.Type.NamedType();
        foreach (var child in context.GetSelections(payload, context.Selection))
        {
            if (child.Field.Name == entity.LookupField)
            {
                SelectionBuilder.Build(entity, child, context, schema.Options.MaxSelectionDepth);
            }
        }
    }

    /// <summary>
    /// Gives the payload of an entity the mutation wrote, as the core returned it after the commit.
    /// </summary>
    /// <param name="entity">The entity's type.</param>
    /// <param name="item">The entity.</param>
    /// <returns>The payload, with the entity's key.</returns>
    internal static Payload Of(GraphQLSchemaModel.Entity entity, object item)
        => new([.. entity.Keys.Select(k => k.Descriptor.GetValue(item))]);

    /// <summary>
    /// Gives the resolver of the payload's entity field: the entity re-read by key, with what the field selects, as an
    /// operation of its own; <see langword="null"/> when the caller cannot see it.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity's type.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate ReRead(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            var values = context.Parent<Payload>().Key;
            IReadOnlyList<(IGraphQLProperty, object?)> key = [.. entity.Keys.Select((k, i) => (k.Descriptor, values[i]))];
            var selection = SelectionBuilder.Build(entity, context.Selection, context, schema.Options.MaxSelectionDepth);
            var caller = state.Caller(context.Path);
            return await ReadResolvers.FindAsync(state, entity, caller, key, selection, schema, context).ConfigureAwait(false);
        });

    /// <summary>
    /// Gives the resolver of a key field of the payload, which reads the key's value from the payload.
    /// </summary>
    /// <param name="index">The key property's place in <see cref="GraphQLSchemaModel.Entity.Keys"/>.</param>
    /// <returns>The resolver.</returns>
    internal static PureFieldDelegate Key(int index)
        => context => context.Parent<Payload>().Key[index];

    /// <summary>
    /// What a mutation answers: the key of the entity it inserted, updated or deleted.
    /// </summary>
    /// <param name="Key">
    /// The key values, in the order of <see cref="GraphQLSchemaModel.Entity.Keys"/>, each of its property's type.
    /// </param>
    internal sealed record Payload(IReadOnlyList<object?> Key);
}

using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// The resolvers of an insert mutation, <c>create{Entity}(input:)</c>. The mutation field builds the entity from its
/// input through the descriptors of the schema model and inserts it as one operation of the request's caller, through
/// <see cref="OperationGate"/>, so that the insert hooks, the item-only rule and the core's transaction apply; what
/// stops the insert is one error on the mutation field. Once the insert has committed, the mutation field never fails:
/// the payload's key fields come from the inserted entity, and the payload's entity field re-reads the entity by key
/// as one more operation, through the read pipeline, so that it holds only what the caller may see. Any failure of the
/// re-read is one error on that field alone, which is then null; a failed mutation would invite a retry, and a retry
/// would insert a duplicate.
/// </summary>
internal static class InsertResolver
{
    /// <summary>
    /// The argument of an insert mutation that holds the new entity's values.
    /// </summary>
    internal const string Input = "input";

    /// <summary>
    /// Gives the resolver of an insert mutation, which answers an <see cref="InsertPayload"/>. Everything that can be
    /// refused without the database is refused before the insert, so that nothing is written: the input's values, and
    /// the depth of what the payload's entity field selects.
    /// </summary>
    /// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The entity type to insert, which <see cref="GraphQLSchemaModel.Entity.CanInsert"/>.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate Insert<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
        GraphQLSchemaModel schema,
        GraphQLSchemaModel.Entity entity,
        ILogger logger)
        where TContext : DbContext
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            // The payload's selection is checked now, so that a selection too deep is refused before anything is
            // written; its re-read builds the same selection again.
            var payload = (ObjectType)context.Selection.Type.NamedType();
            foreach (var child in context.GetSelections(payload, context.Selection))
            {
                if (child.Field.Name == entity.LookupField)
                {
                    SelectionBuilder.Build(entity, child, context, schema.Options.MaxSelectionDepth);
                }
            }

            var item = entity.Set.CreateItem(Values(entity, context.ArgumentLiteral<IValueNode>(Input)));
            var caller = state.CallerFor<TContext>();
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.InsertAsync(caller, item, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            return result.IsSuccess
                ? new InsertPayload(result.Value)
                : throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
        });

    /// <summary>
    /// Gives the resolver of the payload's entity field: the inserted entity re-read by key, with what the field
    /// selects, as an operation of its own; <see langword="null"/> when the caller cannot see it.
    /// </summary>
    /// <param name="schema">The schema model, whose options apply when the field runs.</param>
    /// <param name="entity">The inserted entity's type.</param>
    /// <param name="logger">Receives the server faults.</param>
    /// <returns>The resolver.</returns>
    internal static FieldResolverDelegate ReRead(GraphQLSchemaModel schema, GraphQLSchemaModel.Entity entity, ILogger logger)
        => context => ReadResolvers.ResolveAsync(context, logger, async state =>
        {
            var options = schema.Options;
            var inserted = context.Parent<InsertPayload>().Item;
            IReadOnlyList<(IGraphQLProperty, object?)> key = [.. entity.Keys.Select(k => (k.Descriptor, k.Descriptor.GetValue(inserted)))];
            var selection = SelectionBuilder.Build(entity, context.Selection, context, options.MaxSelectionDepth);
            var caller = state.Caller;
            var result = await OperationGate.RunAsync(
                state,
                () => entity.Set.FindAsync(caller, key, selection, context.RequestAborted),
                context.RequestAborted).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                throw new GraphQLException(ProblemErrors.ToError(result.Problem!, state.User, context.Path));
            }

            if (result.Value is { } item)
            {
                ReadResolvers.CheckEntityCount(entity, selection, [item], options.MaxEntitiesPerField);
            }

            return result.Value;
        });

    /// <summary>
    /// Gives the resolver of a key field of the payload, which reads the key from the inserted entity.
    /// </summary>
    /// <param name="key">The key property.</param>
    /// <returns>The resolver.</returns>
    internal static PureFieldDelegate Key(GraphQLSchemaModel.Scalar key)
    {
        var descriptor = key.Descriptor;
        return context => descriptor.GetValue(context.Parent<InsertPayload>().Item);
    }

    /// <summary>
    /// Reads the input's fields as the properties they set, refusing <c>null</c> for a property that cannot be null.
    /// A field left out is not set, so the property keeps the value the entity's constructor gave it.
    /// </summary>
    private static List<(IGraphQLProperty Property, object? Value)> Values(GraphQLSchemaModel.Entity entity, IValueNode input)
    {
        if (input is not ObjectValueNode fields)
        {
            throw new GraphQLArgumentException($"The argument '{Input}' must be an object of {entity.InsertInputTypeName}.");
        }

        var values = new List<(IGraphQLProperty, object?)>();
        foreach (var field in fields.Fields)
        {
            var name = field.Name.Value;
            var scalar = entity.InsertInputs.FirstOrDefault(s => s.FieldName == name)
                ?? throw new GraphQLArgumentException($"The field '{name}' is not a field of {entity.InsertInputTypeName}.");
            if (field.Value is NullValueNode && !scalar.IsNullable)
            {
                throw new GraphQLArgumentException($"The property '{scalar.FieldName}' of {entity.TypeName} cannot be null.");
            }

            values.Add((scalar.Descriptor, InputLiterals.Read(entity, scalar, field.Value)));
        }

        return values;
    }

    /// <summary>
    /// What an insert mutation answers: the inserted entity, as the core returned it after the commit, from which the
    /// payload's key fields are read and its entity field re-reads.
    /// </summary>
    /// <param name="Item">The inserted entity.</param>
    internal sealed record InsertPayload(object Item);
}

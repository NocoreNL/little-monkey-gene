using HotChocolate.Language;
using HotChocolate.Resolvers;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the arguments of an operation's root field as the operation table's <see cref="OperationEntry.CreateArgs"/>
/// takes them: by the member names of the arguments record, each value converted to its CLR type. A function takes
/// them as the field's arguments, after the key arguments of one bound to an entity; an action as the fields of its
/// <c>input</c>, with the key fields among them. Scalars and enums are read with <see cref="InputLiterals"/>, records
/// are made through their <see cref="RecordEntry"/>, and lists become a list of their converted elements. A value that
/// is absent or <c>null</c> is left out, so that a nullable member is <see langword="null"/> and a required one is
/// refused by the table's factory, naming it.
/// </summary>
internal static class OperationInputs
{
    /// <summary>
    /// Reads the key of the entity an operation is bound to and the values of its parameters.
    /// </summary>
    /// <param name="op">The operation.</param>
    /// <param name="context">The root field's resolver context.</param>
    /// <returns>
    /// The key as Core takes it (each part of its key property's type; one value, or an array in key order for a
    /// composite key), or <see langword="null"/> when the operation is not bound to an entity; and the values by member
    /// name of the arguments record.
    /// </returns>
    /// <exception cref="GraphQLBadRequestException">A key field is missing, or a value is not valid.</exception>
    internal static (object? Key, IReadOnlyDictionary<string, object?> Values) Read(GraphQLSchemaModel.OperationModel op, IResolverContext context)
    {
        ArgumentNullException.ThrowIfNull(op);
        ArgumentNullException.ThrowIfNull(context);
        var bound = op.Core.Binding == BindingKind.Entity ? op.Bound : null;
        Func<string, IValueNode?> argument;
        object? key = null;
        if (op.IsMutation)
        {
            // An action without parameters that is not bound to an entity has no input.
            var input = op.InputTypeName is null
                ? new ObjectValueNode()
                : context.ArgumentLiteral<IValueNode>(MutationInputs.Argument) as ObjectValueNode
                    ?? throw new GraphQLBadRequestException($"The argument '{MutationInputs.Argument}' must be an object of {op.InputTypeName}.");
            argument = name => input.Fields.FirstOrDefault(f => f.Name.Value == name)?.Value;
            if (bound is not null)
            {
                key = KeyOf(MutationInputs.Key(bound, input));
            }
        }
        else
        {
            argument = name => context.ArgumentLiteral<IValueNode>(name);
            if (bound is not null)
            {
                var parts = new List<(IGraphQLProperty, object?)>(bound.Keys.Count);
                foreach (var scalar in bound.Keys)
                {
                    var literal = argument(scalar.FieldName);
                    if (literal is null or NullValueNode)
                    {
                        throw new GraphQLBadRequestException($"The key argument '{scalar.FieldName}' of {op.FieldName} is required.");
                    }

                    parts.Add((scalar.Descriptor, scalar.Descriptor.ClrValue(InputLiterals.Read(bound, scalar, literal))));
                }

                key = KeyOf(parts);
            }
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in op.Arguments)
        {
            if (argument(parameter.FieldName) is { } literal
                && Convert(op, parameter.Value, literal, $"parameter '{parameter.FieldName}' of {op.FieldName}") is { } value)
            {
                values[parameter.MemberName] = value;
            }
        }

        return (key, values);
    }

    /// <summary>
    /// Builds the arguments record of an operation from the values read for it, turning a refusal of the table's
    /// factory (an <see cref="OperationArgumentException"/>: a required parameter without a value) into a bad argument;
    /// any other exception of the factory is a bug in the table, answered as <c>INTERNAL</c>.
    /// </summary>
    /// <param name="op">The operation.</param>
    /// <param name="values">The values by member name, from <see cref="Read"/>.</param>
    /// <returns>The arguments record.</returns>
    /// <exception cref="GraphQLBadRequestException">The factory refused the values.</exception>
    internal static object CreateArgs(GraphQLSchemaModel.OperationModel op, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(op);
        try
        {
            return op.Entry.CreateArgs(values);
        }
        catch (OperationArgumentException e)
        {
            throw new GraphQLBadRequestException(e.Message);
        }
    }

    private static object KeyOf(IReadOnlyList<(IGraphQLProperty Property, object? Value)> key)
        => key.Count == 1 ? key[0].Value! : key.Select(k => k.Value!).ToArray();

    /// <summary>
    /// Converts a literal to the CLR value a parameter or a record member takes; <see langword="null"/> for a null
    /// literal, which the caller leaves out.
    /// </summary>
    private static object? Convert(GraphQLSchemaModel.OperationModel op, GraphQLSchemaModel.ValueModel model, IValueNode literal, string subject)
    {
        if (literal is NullValueNode)
        {
            return null;
        }

        if (model.IsCollection)
        {
            // GraphQL takes a single value where a list is expected as a list of that value.
            IReadOnlyList<IValueNode> items = literal is ListValueNode list ? list.Items : [literal];
            var element = model with { IsCollection = false, IsNullable = model.ElementIsNullable };
            var values = new List<object?>(items.Count);
            foreach (var item in items)
            {
                var value = Convert(op, element, item, subject);
                values.Add(value is not null || element.IsNullable
                    ? value
                    : throw new GraphQLBadRequestException($"The {subject} cannot contain null."));
            }

            return values;
        }

        if (model.Record is { } record)
        {
            var input = literal as ObjectValueNode
                ?? throw new GraphQLBadRequestException($"The value '{Excerpt.Of(literal.ToString())}' is not valid for {subject}, of type {model.NamedType}.");
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var member in record.InputFields ?? [])
            {
                if (input.Fields.FirstOrDefault(f => f.Name.Value == member.FieldName)?.Value is { } memberLiteral
                    && Convert(op, member.Value, memberLiteral, $"member '{member.FieldName}' of {subject}") is { } value)
                {
                    values[member.MemberName] = value;
                }
            }

            try
            {
                return record.Entry.CreateRecord(values, op.Core.Name);
            }
            catch (OperationArgumentException e)
            {
                throw new GraphQLBadRequestException(e.Message);
            }
        }

        var read = InputLiterals.ReadValue(model.NamedType, model.Enum, literal, subject);
        return GraphQLValueConverter.TryConvert(read, model.ClrType, out var converted) && converted is not null
            ? converted
            : throw new GraphQLBadRequestException($"The value '{Excerpt.Of(literal.ToString())}' is not valid for {subject}, of type {model.NamedType}.");
    }
}

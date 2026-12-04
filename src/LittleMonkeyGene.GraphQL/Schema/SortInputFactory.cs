using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the input types of the <c>order</c> argument and reads it: <c>SortEnumType</c> (<c>ASC</c>, <c>DESC</c>) and
/// <c>{Entity}SortInput</c> per entity type, with a field per scalar property of the root entity whose values have an
/// order (<see cref="GraphQLScalars.HasOrder"/>; enums included). Navigations are not offered: a cursor over an ordering
/// through a navigation cannot tell a hidden related entity from a missing one (the design's "Deferred: cursors over
/// navigated orderings").
/// </summary>
internal static class SortInputFactory
{
    /// <summary>
    /// The argument of a root list field that orders it.
    /// </summary>
    internal const string Argument = "order";

    /// <summary>
    /// The name of the enum type of a sort field.
    /// </summary>
    internal const string Direction = "SortEnumType";

    private const string Ascending = "ASC";

    private const string Descending = "DESC";

    /// <summary>
    /// Tells whether a root list field of an entity type can be ordered: whether the entity type has a scalar to order by.
    /// </summary>
    /// <param name="entity">The entity type.</param>
    /// <returns>Whether the field has an <c>order</c> argument.</returns>
    internal static bool CanOrder(GraphQLSchemaModel.Entity entity) => entity.Scalars.Any(IsSortable);

    /// <summary>
    /// Creates the input types.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <returns>The types.</returns>
    internal static IReadOnlyList<ITypeSystemMember> Create(GraphQLSchemaModel schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var direction = new EnumTypeConfiguration(Direction, "The direction of an ordering.");
        direction.Values.Add(new EnumValueConfiguration(Ascending, runtimeValue: Ascending) { Description = "Smallest first; null before every value, on every database." });
        direction.Values.Add(new EnumValueConfiguration(Descending, runtimeValue: Descending) { Description = "Largest first; null after every value, on every database." });
        var types = new List<ITypeSystemMember> { EnumType.CreateUnsafe(direction) };
        foreach (var entity in schema.Entities.Where(CanOrder))
        {
            var type = new InputObjectTypeConfiguration(
                entity.SortTypeName,
                $"An ordering of {entity.Set.Name} by one or more of their properties, in the order given; the key breaks ties.");
            foreach (var scalar in entity.Scalars.Where(IsSortable))
            {
                type.Fields.Add(new InputFieldConfiguration(scalar.FieldName, null, TypeReference.Parse(Direction)));
            }

            types.Add(InputObjectType.CreateUnsafe(type));
        }

        return types;
    }

    /// <summary>
    /// Reads an <c>order</c> argument into the columns of the ordering: the ones it names, each once, then the key
    /// properties it does not name, ascending, as Core appends them.
    /// </summary>
    /// <param name="entity">The entity type of the field.</param>
    /// <param name="order">The argument's value, with variables substituted; <see cref="NullValueNode"/> when absent.</param>
    /// <returns>The columns, and how many of them the argument named (the rest are the appended key).</returns>
    /// <exception cref="GraphQLBadRequestException">
    /// The argument names a navigation, a field that is not a sortable property, or not a direction.
    /// </exception>
    internal static (IReadOnlyList<(GraphQLSchemaModel.Scalar Column, bool Descending)> Columns, int Given) Read(
        GraphQLSchemaModel.Entity entity,
        IValueNode order)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(order);
        var columns = new List<(GraphQLSchemaModel.Scalar Column, bool Descending)>();
        IReadOnlyList<IValueNode> items = order switch
        {
            NullValueNode => [],
            ListValueNode list => list.Items,
            _ => [order], // a single value stands for a list of one
        };
        foreach (var item in items)
        {
            if (item is not ObjectValueNode sort)
            {
                throw new GraphQLBadRequestException($"The argument '{Argument}' takes {entity.SortTypeName} values.");
            }

            foreach (var field in sort.Fields)
            {
                var name = field.Name.Value;
                if (field.Value is NullValueNode)
                {
                    continue;
                }

                var column = entity.Scalars.FirstOrDefault(s => s.FieldName == name && IsSortable(s))
                    ?? throw new GraphQLBadRequestException(entity.Navigations.Any(n => n.FieldName == name)
                        ? $"The argument '{Argument}' cannot order {entity.ListField} through the navigation '{name}'."
                        : $"{entity.SortTypeName} has no field '{name}'.");
                var descending = field.Value switch
                {
                    EnumValueNode { Value: Ascending } or StringValueNode { Value: Ascending } => false,
                    EnumValueNode { Value: Descending } or StringValueNode { Value: Descending } => true,
                    _ => throw new GraphQLBadRequestException(
                        $"The value '{Excerpt.Of(field.Value.ToString())}' of '{name}' is not a {Direction}."),
                };

                // A column already ordered by is a tie no later ordering of it can break.
                if (!columns.Exists(c => c.Column == column))
                {
                    columns.Add((column, descending));
                }
            }
        }

        var given = columns.Count;
        foreach (var key in entity.Keys)
        {
            if (!columns.Exists(c => c.Column == key))
            {
                columns.Add((key, false));
            }
        }

        return (columns, given);
    }

    private static bool IsSortable(GraphQLSchemaModel.Scalar scalar) => GraphQLScalars.HasOrder(scalar.TypeName);
}

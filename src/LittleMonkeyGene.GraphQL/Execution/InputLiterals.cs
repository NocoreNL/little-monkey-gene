using HotChocolate.Language;
using HotChocolate.Types;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the literal of a property's value, in a <c>where</c> or an insert input, as the scalar or enum the schema
/// model gives the property, with the scalars of <see cref="GraphQLScalars"/>.
/// </summary>
internal static class InputLiterals
{
    /// <summary>
    /// Reads a literal as its scalar or enum.
    /// </summary>
    /// <param name="entity">The entity type the property belongs to, named in messages.</param>
    /// <param name="scalar">The property.</param>
    /// <param name="literal">The literal; a variable's value arrives as a literal too.</param>
    /// <returns>
    /// The value as the scalar gives it, the CLR member name for an enum, or <see langword="null"/> for a null
    /// literal; the property's descriptor converts it to the property's type.
    /// </returns>
    /// <exception cref="GraphQLBadRequestException">The literal is not a value of the property's scalar or enum.</exception>
    internal static object? Read(GraphQLSchemaModel.Entity entity, GraphQLSchemaModel.Scalar scalar, IValueNode literal)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(scalar);
        ArgumentNullException.ThrowIfNull(literal);
        if (literal is NullValueNode)
        {
            return null;
        }

        if (scalar.Enum is { } enumType)
        {
            // By the schema's mapping of GraphQL value names to CLR members. A variable may arrive as a string.
            var name = literal switch
            {
                EnumValueNode e => e.Value,
                StringValueNode s => s.Value,
                _ => null,
            };
            return enumType.Values.FirstOrDefault(v => v.Name == name).ClrName
                ?? throw new GraphQLBadRequestException(
                    $"The value '{Excerpt.Of(literal.ToString())}' is not a value of {enumType.Name} for property '{scalar.FieldName}' of {entity.TypeName}.");
        }

        if (GraphQLScalars.Named(scalar.TypeName)?.Literals is { } leaf)
        {
            try
            {
                return leaf.CoerceInputLiteral(literal);
            }
            catch (LeafCoercionException)
            {
                throw new GraphQLBadRequestException(
                    $"The value '{Excerpt.Of(literal.ToString())}' is not valid for property '{scalar.FieldName}' of {entity.TypeName}, of type {scalar.TypeName}.");
            }
        }

        throw new GraphQLBadRequestException($"The property '{scalar.FieldName}' of {entity.TypeName} has no scalar to read its value with.");
    }
}

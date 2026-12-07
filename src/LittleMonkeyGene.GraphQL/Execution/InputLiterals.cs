using HotChocolate.Language;
using HotChocolate.Types;

namespace LittleMonkeyGene;

/// <summary>
/// Reads the literal of a property's value, in a <c>where</c> or an insert input, or of an operation's argument, as the
/// scalar or enum the schema model gives it, with the scalars of <see cref="GraphQLScalars"/>.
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
        return ReadValue(scalar.TypeName, scalar.Enum, literal, $"property '{scalar.FieldName}' of {entity.TypeName}");
    }

    /// <summary>
    /// Reads a literal as the scalar or enum of a value an operation takes.
    /// </summary>
    /// <param name="typeName">The name of the value's scalar or enum type.</param>
    /// <param name="enumType">The enum type, when the value is an enum.</param>
    /// <param name="literal">The literal; a variable's value arrives as a literal too.</param>
    /// <param name="subject">What the value is for, in messages: <c>parameter 'minPrice' of priceCount</c>.</param>
    /// <returns>
    /// The value as the scalar gives it, the CLR member name for an enum, or <see langword="null"/> for a null
    /// literal; the caller converts it to the value's CLR type.
    /// </returns>
    /// <exception cref="GraphQLBadRequestException">The literal is not a value of the scalar or enum.</exception>
    internal static object? ReadValue(string typeName, GraphQLSchemaModel.EnumModel? enumType, IValueNode literal, string subject)
    {
        ArgumentNullException.ThrowIfNull(typeName);
        ArgumentNullException.ThrowIfNull(literal);
        if (literal is NullValueNode)
        {
            return null;
        }

        if (enumType is not null)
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
                    $"The value '{Excerpt.Of(literal.ToString())}' is not a value of {enumType.Name} for {subject}.");
        }

        if (GraphQLScalars.Named(typeName)?.Literals is { } leaf)
        {
            try
            {
                return leaf.CoerceInputLiteral(literal);
            }
            catch (LeafCoercionException)
            {
                throw new GraphQLBadRequestException(
                    $"The value '{Excerpt.Of(literal.ToString())}' is not valid for {subject}, of type {typeName}.");
            }
        }

        throw new GraphQLBadRequestException($"The {subject} has no scalar to read its value with.");
    }
}

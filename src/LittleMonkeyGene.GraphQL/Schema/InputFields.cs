using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the key and concurrency token fields that the update, delete and action inputs, and the key arguments of
/// the lookup field and the bound functions, share, so that each is written once.
/// </summary>
internal static class InputFields
{
    /// <summary>
    /// Creates one required input field per key property of an entity type, in key order.
    /// </summary>
    /// <param name="entity">The entity type whose key the fields give.</param>
    /// <returns>The fields.</returns>
    internal static IEnumerable<InputFieldConfiguration> Keys(GraphQLSchemaModel.Entity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        foreach (var key in entity.Keys)
        {
            yield return new InputFieldConfiguration(key.FieldName, KeyDescription(key, entity), TypeReference.Parse(key.TypeName + "!"));
        }
    }

    /// <summary>
    /// Adds one required argument per key property of an entity type to a field, in key order, as the entity's lookup
    /// field and a function bound to one entity of the type take them.
    /// </summary>
    /// <param name="field">The field that takes the key.</param>
    /// <param name="entity">The entity type whose key the arguments give.</param>
    internal static void AddKeyArguments(ObjectFieldConfiguration field, GraphQLSchemaModel.Entity entity)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(entity);
        foreach (var key in entity.Keys)
        {
            field.Arguments.Add(new ArgumentConfiguration(key.FieldName, KeyDescription(key, entity), TypeReference.Parse(key.TypeName + "!")));
        }
    }

    /// <summary>
    /// Creates the nullable <c>concurrencyToken</c> input field.
    /// </summary>
    /// <param name="entity">The entity type the token was read with.</param>
    /// <param name="refused">What happens on a changed entity: "the update is refused", "the delete is refused" or "the action is refused".</param>
    /// <returns>The field.</returns>
    internal static InputFieldConfiguration Token(GraphQLSchemaModel.Entity entity, string refused)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(refused);
        return new InputFieldConfiguration(
            GraphQLNames.ConcurrencyToken,
            $"The {GraphQLNames.ConcurrencyToken} the {entity.TypeName} was read with; when given, {refused} with PRECONDITION_FAILED if the {entity.TypeName} has changed since. Left out or null, nothing is compared.",
            TypeReference.Parse("String"));
    }

    private static string KeyDescription(GraphQLSchemaModel.Scalar key, GraphQLSchemaModel.Entity entity) =>
        $"The {key.FieldName} of the {entity.TypeName}.";
}

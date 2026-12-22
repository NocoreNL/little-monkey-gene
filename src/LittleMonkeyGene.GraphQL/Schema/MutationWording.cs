namespace LittleMonkeyGene;

/// <summary>
/// The descriptions in which the insert, update and delete mutations of an entity type differ, so that one builder
/// serves the three.
/// </summary>
/// <param name="Written">The word the payload's key fields call the entity: <c>new</c>, <c>updated</c> or <c>deleted</c>.</param>
/// <param name="Field">The description of the mutation field.</param>
/// <param name="Argument">The description of the field's <c>input</c> argument.</param>
/// <param name="InputType">The description of the input type.</param>
/// <param name="Value">The description of a value field that cannot be null, from its name; none for a delete.</param>
/// <param name="Payload">The description of the payload type.</param>
/// <param name="EntityField">The description of the payload's entity field; none for a delete.</param>
/// <param name="TokenRefused">
/// What the concurrency token's description says happens when the entity has changed since it was read; none for an
/// insert, which takes no token.
/// </param>
internal sealed record MutationWording(
    string Written,
    Func<GraphQLSchemaModel.Entity, string> Field,
    Func<GraphQLSchemaModel.Entity, string> Argument,
    Func<GraphQLSchemaModel.Entity, string> InputType,
    Func<string, string>? Value,
    Func<GraphQLSchemaModel.Entity, string> Payload,
    Func<GraphQLSchemaModel.Entity, string>? EntityField,
    string? TokenRefused)
{
    /// <summary>
    /// Gets the wording of an insert.
    /// </summary>
    internal static MutationWording Insert { get; } = new(
        "new",
        e => $"Inserts a {e.TypeName} through the insert hooks; null with an error when the insert is refused. Once inserted, the field is not null: a failure to read the new {e.TypeName} back is an error on its {e.LookupField} field alone.",
        e => $"The values of the new {e.TypeName}.",
        e => $"The values of a new {e.TypeName}; a field left out keeps the property's default, and values the database sets are not taken.",
        name => $"Cannot be null; left out, the {name} keeps its default.",
        e => $"A {e.TypeName} that was inserted.",
        e => $"The new {e.TypeName}, read back as the caller sees it; null when the caller may not see it, or with an error when reading it back failed.",
        null);

    /// <summary>
    /// Gets the wording of an update.
    /// </summary>
    internal static MutationWording Update { get; } = new(
        "updated",
        e => $"Updates a {e.TypeName} through the update hooks, changing only the fields the input holds; null with an error when the update is refused, or when no {e.TypeName} the caller can see has the key.{Precondition(e, "update")} Once updated, the field is not null: a failure to read the {e.TypeName} back is an error on its {e.LookupField} field alone.",
        e => $"The key of the {e.TypeName} to update and its new values.",
        e => $"The key of a {e.TypeName} to update and its new values; a field left out is not changed, and values the database sets are not taken.",
        name => $"Cannot be null; left out, the {name} is not changed.",
        e => $"A {e.TypeName} that was updated.",
        e => $"The updated {e.TypeName}, read back as the caller sees it; null when the caller may no longer see it, or with an error when reading it back failed.",
        "the update is refused");

    /// <summary>
    /// Gets the wording of a delete.
    /// </summary>
    internal static MutationWording Delete { get; } = new(
        "deleted",
        e => $"Deletes a {e.TypeName} through the delete hooks; null with an error when the delete is refused, or when no {e.TypeName} the caller can see has the key.{Precondition(e, "delete")}",
        e => $"The key of the {e.TypeName} to delete.",
        e => $"The key of a {e.TypeName} to delete.",
        null,
        e => $"A {e.TypeName} that was deleted.",
        null,
        "the delete is refused");

    private static string Precondition(GraphQLSchemaModel.Entity entity, string verb) =>
        entity.HasConcurrency
            ? $" With a {GraphQLNames.ConcurrencyToken}, the {verb} is refused when the {entity.TypeName} has changed since it was read."
            : string.Empty;
}

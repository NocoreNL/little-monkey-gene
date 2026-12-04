using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the input types of the <c>where</c> argument, which <see cref="WhereTranslator"/> reads:
/// <list type="bullet">
/// <item><c>{Entity}FilterInput</c> per entity type, with <c>and</c>, <c>or</c>, a field per scalar property typed by its
/// operation input, a field per reference navigation typed <c>{Target}ReferenceFilterInput</c>, and a field per
/// collection navigation typed <c>{Target}ListFilterInput</c>;</item>
/// <item><c>{Entity}ReferenceFilterInput</c> for every entity type a reference leads to: the fields of its filter input
/// and <c>eq</c> / <c>neq</c>, which take <c>null</c> or a filter;</item>
/// <item><c>{Entity}ListFilterInput</c> for every entity type a collection leads to, with <c>some</c>, <c>all</c> and
/// <c>none</c>;</item>
/// <item><c>{Scalar}OperationFilterInput</c> per scalar or enum a property has, with <c>eq</c> and <c>neq</c>, the
/// orderings <c>gt</c>, <c>gte</c>, <c>lt</c> and <c>lte</c> on types that have an order (not <c>Boolean</c>,
/// <c>UUID</c> or <c>Base64String</c>), and <c>contains</c>, <c>startsWith</c> and <c>endsWith</c> on
/// <c>String</c>.</item>
/// </list>
/// Every field is nullable: a field left out or set to <c>null</c> is no condition, except <c>eq</c> and <c>neq</c>.
/// A member named <c>and</c> or <c>or</c>, or on a reference filter <c>eq</c> or <c>neq</c>, is left out of the filter
/// input, which the schema model warns about.
/// </summary>
internal static class FilterInputFactory
{
    // Scalars without an order a client can rely on: comparisons of them are equality only.
    private static readonly HashSet<string> Unordered = new(StringComparer.Ordinal) { "Boolean", "UUID", "Base64String" };

    /// <summary>
    /// Creates the input types.
    /// </summary>
    /// <param name="schema">The schema model.</param>
    /// <returns>The input types.</returns>
    internal static IReadOnlyList<ITypeSystemMember> Create(GraphQLSchemaModel schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var types = new List<ITypeSystemMember>();
        var navigations = schema.Entities.SelectMany(e => e.Navigations).ToList();
        foreach (var entity in schema.Entities)
        {
            types.Add(InputObjectType.CreateUnsafe(Filter(entity, reference: false)));
            if (navigations.Any(n => !n.IsCollection && n.Target == entity))
            {
                types.Add(InputObjectType.CreateUnsafe(Filter(entity, reference: true)));
            }

            if (navigations.Any(n => n.IsCollection && n.Target == entity))
            {
                types.Add(InputObjectType.CreateUnsafe(List(entity)));
            }
        }

        foreach (var typeName in schema.Entities.SelectMany(e => e.Scalars).Select(s => s.TypeName).Distinct(StringComparer.Ordinal))
        {
            types.Add(InputObjectType.CreateUnsafe(Operations(typeName)));
        }

        return types;
    }

    /// <summary>
    /// Tells whether the values of a scalar have an order that <c>gt</c>, <c>gte</c>, <c>lt</c> and <c>lte</c> compare.
    /// </summary>
    /// <param name="typeName">The scalar's or enum's GraphQL name.</param>
    /// <returns>Whether the operation input of the type has the orderings.</returns>
    internal static bool HasOrder(string typeName) => !Unordered.Contains(typeName);

    /// <summary>
    /// Tells whether a member's field takes a name the filter input of its entity type already uses.
    /// </summary>
    /// <param name="fieldName">The member's GraphQL field name.</param>
    /// <param name="reference">Whether the input filters a reference, which has <c>eq</c> and <c>neq</c> as well.</param>
    /// <returns>Whether the member is left out of the filter input.</returns>
    internal static bool IsReserved(string fieldName, bool reference)
        => fieldName is WhereTranslator.And or WhereTranslator.Or
            || (reference && fieldName is WhereTranslator.Eq or WhereTranslator.Neq);

    private static InputObjectTypeConfiguration Filter(GraphQLSchemaModel.Entity entity, bool reference)
    {
        var type = reference
            ? new InputObjectTypeConfiguration(
                entity.ReferenceFilterTypeName,
                $"Conditions on a reference to a {entity.TypeName}. A hidden {entity.TypeName} matches no condition on its members and reads as null.")
            : new InputObjectTypeConfiguration(entity.FilterTypeName, $"Conditions on a {entity.TypeName}, all of which must hold.");
        type.Fields.Add(Field(WhereTranslator.And, "Conditions that must all hold.", $"[{entity.FilterTypeName}!]"));
        type.Fields.Add(Field(WhereTranslator.Or, "Conditions of which at least one must hold.", $"[{entity.FilterTypeName}!]"));
        if (reference)
        {
            type.Fields.Add(Field(
                WhereTranslator.Eq,
                $"null: there is no {entity.TypeName} the caller may see. A filter: there is one, and it matches the filter.",
                entity.FilterTypeName));
            type.Fields.Add(Field(
                WhereTranslator.Neq,
                $"null: there is a {entity.TypeName} the caller may see. A filter: there is none that matches the filter.",
                entity.FilterTypeName));
        }

        foreach (var scalar in entity.Scalars.Where(s => !IsReserved(s.FieldName, reference)))
        {
            type.Fields.Add(Field(scalar.FieldName, null, GraphQLNames.OperationFilter(scalar.TypeName)));
        }

        foreach (var navigation in entity.Navigations.Where(n => !IsReserved(n.FieldName, reference)))
        {
            type.Fields.Add(navigation.IsCollection
                ? Field(navigation.FieldName, $"Conditions on the {navigation.FieldName} the caller may see.", navigation.Target.ListFilterTypeName)
                : Field(navigation.FieldName, $"Conditions on the {navigation.FieldName}.", navigation.Target.ReferenceFilterTypeName));
        }

        return type;
    }

    private static InputObjectTypeConfiguration List(GraphQLSchemaModel.Entity entity)
    {
        var type = new InputObjectTypeConfiguration(
            entity.ListFilterTypeName,
            $"Conditions on a list of {entity.TypeName}, over the ones the caller may see.");
        type.Fields.Add(Field(WhereTranslator.Some, $"At least one {entity.TypeName} matches.", entity.FilterTypeName));
        type.Fields.Add(Field(WhereTranslator.All, $"Every {entity.TypeName} matches; true when there are none.", entity.FilterTypeName));
        type.Fields.Add(Field(WhereTranslator.None, $"No {entity.TypeName} matches.", entity.FilterTypeName));
        return type;
    }

    private static InputObjectTypeConfiguration Operations(string typeName)
    {
        var type = new InputObjectTypeConfiguration(GraphQLNames.OperationFilter(typeName), $"Conditions on a value of type {typeName}.");
        type.Fields.Add(Field(WhereTranslator.Eq, "Equal to the value; null only on a property that can be null.", typeName));
        type.Fields.Add(Field(WhereTranslator.Neq, "Not equal to the value; null only on a property that can be null.", typeName));
        if (HasOrder(typeName))
        {
            type.Fields.Add(Field(WhereTranslator.Gt, "Greater than the value.", typeName));
            type.Fields.Add(Field(WhereTranslator.Gte, "Greater than or equal to the value.", typeName));
            type.Fields.Add(Field(WhereTranslator.Lt, "Less than the value.", typeName));
            type.Fields.Add(Field(WhereTranslator.Lte, "Less than or equal to the value.", typeName));
        }

        if (typeName == "String")
        {
            type.Fields.Add(Field(WhereTranslator.Contains, "Contains the value.", typeName));
            type.Fields.Add(Field(WhereTranslator.StartsWith, "Starts with the value.", typeName));
            type.Fields.Add(Field(WhereTranslator.EndsWith, "Ends with the value.", typeName));
        }

        return type;
    }

    private static InputFieldConfiguration Field(string name, string? description, string typeName)
        => new(name, description, TypeReference.Parse(typeName));
}

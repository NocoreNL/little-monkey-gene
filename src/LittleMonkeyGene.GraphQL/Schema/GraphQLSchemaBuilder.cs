using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Metadata;
using static LittleMonkeyGene.GraphQLSchemaModel;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the entity types of a <see cref="GraphQLSchemaModel"/>. Core's <see cref="ExposedModelBuilder"/> decides what
/// is exposed, leaving out with a warning whatever has no descriptor or, by <see cref="GraphQLExposureRules"/>, no
/// GraphQL equivalent, and without one what the API configuration hides; this class maps what it keeps to entity types,
/// adds the operations, and checks that the GraphQL names do not collide. A nested-only entity type keeps its object,
/// filter and sort types, but has no root fields and no mutations, so their names are neither reserved nor checked.
/// </summary>
internal sealed partial class GraphQLSchemaBuilder
{
    private readonly IModel _model;
    private readonly IReadOnlyList<EntitySet> _sets;
    private readonly Func<Type, string, Type, bool, bool>? _canNavigate;
    private readonly ApiModel? _configured;
    private readonly List<string> _warnings = [];
    private readonly Dictionary<string, TypeOwner> _typeNames = new(StringComparer.Ordinal);
    private readonly GraphQLExposureRules _rules;

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLSchemaBuilder"/> class.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">Core's entity sets, built with <see cref="GraphQLProtocol"/>.</param>
    /// <param name="canNavigate">
    /// Tells whether the API can follow a navigation, given the parent type, the name, the target type and whether it
    /// is a collection; a navigation it cannot follow is left out with a warning. <see langword="null"/> accepts all.
    /// </param>
    /// <param name="configured">
    /// The API model whose configuration applies (hidden sets and navigations, nested-only sets);
    /// <see langword="null"/> applies none.
    /// </param>
    internal GraphQLSchemaBuilder(
        IModel model,
        IReadOnlyList<EntitySet> sets,
        Func<Type, string, Type, bool, bool>? canNavigate,
        ApiModel? configured)
    {
        _model = model;
        _sets = sets;
        _canNavigate = canNavigate;
        _configured = configured;
        _rules = new GraphQLExposureRules(ReserveTypeName);
    }

    /// <summary>
    /// Gets the warnings collected by <see cref="Build"/>.
    /// </summary>
    internal IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// Gets the enum types met by <see cref="Build"/>.
    /// </summary>
    internal IReadOnlyList<EnumModel> Enums => _rules.Enums;

    /// <summary>
    /// Builds the entity types and the operations, which <see cref="Operations"/> gives afterwards.
    /// </summary>
    /// <param name="operations">The operations of the API model.</param>
    /// <param name="entries">The entries of the operation table, or <see langword="null"/> when there is none.</param>
    /// <returns>The entity types in the schema, in the order of their sets.</returns>
    /// <exception cref="InvalidOperationException">See <see cref="GraphQLSchemaModel.Build"/>.</exception>
    internal IReadOnlyList<Entity> Build(IReadOnlyList<OperationBinding> operations, IReadOnlyList<OperationEntry>? entries)
    {
        var exposed = ExposedModelBuilder.Build(_model, _sets, _rules, _canNavigate, _configured);
        _warnings.AddRange(exposed.Warnings);

        // First every entity type, so that navigations can lead to any of them afterwards. The rules reserved the enum
        // type names while the pass met them.
        var entities = new List<(Entity Entity, ExposedEntity<EntityProperty, EntityNavigation> Exposed)>();
        foreach (var exposedEntity in exposed.Entities)
        {
            ReserveTypeName(exposedEntity.Set.ClrType);
            entities.Add((BuildEntity(exposedEntity), exposedEntity));
        }

        // The connection, edge and filter types of every set are named after it, so they must not take an entity's or
        // an enum's name either.
        foreach (var (entity, _) in entities)
        {
            ReserveTypeName(entity.ConnectionTypeName, $"the connection type of entity set '{entity.Set.Name}'");
            ReserveTypeName(entity.EdgeTypeName, $"the edge type of entity set '{entity.Set.Name}'");
            ReserveTypeName(entity.FilterTypeName, $"the filter input type of entity type {entity.TypeName}");
            ReserveTypeName(entity.ReferenceFilterTypeName, $"the reference filter input type of entity type {entity.TypeName}");
            ReserveTypeName(entity.ListFilterTypeName, $"the list filter input type of entity type {entity.TypeName}");
            ReserveTypeName(entity.SortTypeName, $"the sort input type of entity type {entity.TypeName}");

            // A nested-only entity type has no mutations, so their types are not in the schema.
            if (entity.NestedOnly)
            {
                continue;
            }

            if (entity.CanInsert)
            {
                ReserveTypeName(entity.InsertInputTypeName, $"the insert input type of entity type {entity.TypeName}");
                ReserveTypeName(entity.InsertPayloadTypeName, $"the insert payload type of entity type {entity.TypeName}");
                CheckPayloadFields(entity, entity.InsertPayloadTypeName, "new");
            }

            if (entity.CanUpdate)
            {
                ReserveTypeName(entity.UpdateInputTypeName, $"the update input type of entity type {entity.TypeName}");
                ReserveTypeName(entity.UpdatePayloadTypeName, $"the update payload type of entity type {entity.TypeName}");
                CheckPayloadFields(entity, entity.UpdatePayloadTypeName, "updated");
            }

            ReserveTypeName(entity.DeleteInputTypeName, $"the delete input type of entity type {entity.TypeName}");
            ReserveTypeName(entity.DeletePayloadTypeName, $"the delete payload type of entity type {entity.TypeName}");
        }

        // The operation filter input types are named after the scalars and enums the properties have.
        foreach (var typeName in entities.SelectMany(e => e.Entity.Scalars).Select(s => s.TypeName).Distinct(StringComparer.Ordinal))
        {
            ReserveTypeName(GraphQLNames.OperationFilter(typeName), $"the operation filter input type of {typeName}");
        }

        var built = BuildOperations([.. entities.Select(e => e.Entity)], operations, entries);
        CheckRootFields([.. entities.Select(e => e.Entity)], built);
        ReserveInputTypeNames(built);
        var byExposed = entities.ToDictionary(e => e.Exposed, e => e.Entity);
        foreach (var (entity, exposedEntity) in entities)
        {
            entity.SetNavigations(BuildNavigations(entity, exposedEntity, byExposed));
            CheckConcurrencyTokenField(entity);
        }

        WarnAboutUnfilterableMembers(entities.Select(e => e.Entity).ToList());
        return [.. entities.Select(e => e.Entity)];
    }

    private static void AddField(HashSet<string> fields, string entity, string member, string field)
    {
        if (!fields.Add(field))
        {
            throw new InvalidOperationException(
                $"Two members of entity type {entity} have the GraphQL field name '{field}', the second is '{member}'; rename one of them.");
        }
    }

    private static void CheckPayloadFields(Entity entity, string payloadTypeName, string which)
    {
        // The payload holds the key fields and the entity under its lookup field's name.
        if (entity.Keys.FirstOrDefault(k => k.FieldName == entity.LookupField) is { } key)
        {
            throw new InvalidOperationException(
                $"The key property '{key.Name}' of entity type {entity.TypeName} has the field name '{key.FieldName}', which {payloadTypeName} gives the {which} {entity.TypeName}; rename the property or the type.");
        }
    }

    private static void CheckRootFields(IReadOnlyList<Entity> entities, IReadOnlyList<GraphQLSchemaModel.OperationModel> operations)
    {
        // The query fields and the mutation fields are fields of two types, so each type's are checked on their own.
        CheckFields(
            [
                .. entities.Where(e => !e.NestedOnly).SelectMany(e => new[] { e.ListField, e.LookupField }.Select(f => (f, Owner.Of(e)))),
                .. operations.Where(o => !o.IsMutation).Select(o => (o.FieldName, Owner.Of(o))),
            ],
            "root field");
        CheckFields(
            [
                .. entities.Where(e => !e.NestedOnly).SelectMany(e => MutationFields(e).Select(f => (f, Owner.Of(e)))),
                .. operations.Where(o => o.IsMutation).Select(o => (o.FieldName, Owner.Of(o))),
            ],
            "mutation field");
    }

    private static string[] MutationFields(Entity entity)
    {
        var fields = new List<string>(3);
        if (entity.CanInsert)
        {
            fields.Add(entity.InsertField);
        }

        if (entity.CanUpdate)
        {
            fields.Add(entity.UpdateField);
        }

        fields.Add(entity.DeleteField);
        return [.. fields];
    }

    private static void CheckFields(IReadOnlyList<(string Field, Owner Owner)> fields, string what)
    {
        var seen = new Dictionary<string, Owner>(StringComparer.Ordinal);
        foreach (var (field, owner) in fields)
        {
            if (!seen.TryAdd(field, owner))
            {
                var first = seen[field];
                var rename = (first.IsOperation, owner.IsOperation) switch
                {
                    (false, false) => "a set or an entity type",
                    (true, true) => "an operation",
                    _ => "the operation",
                };
                throw new InvalidOperationException(
                    $"The {what} '{field}' of {first.Name} and the {what} '{field}' of {owner.Name} have the same name; rename {rename}.");
            }
        }
    }

    private static void CheckConcurrencyTokenField(Entity entity)
    {
        // The token field is added beside the members, so neither a scalar nor a navigation can take its name.
        if (!entity.HasConcurrency)
        {
            return;
        }

        var member = entity.Scalars.Where(s => s.FieldName == GraphQLNames.ConcurrencyToken).Select(s => s.Name)
            .Concat(entity.Navigations.Where(n => n.FieldName == GraphQLNames.ConcurrencyToken).Select(n => n.Name))
            .FirstOrDefault();
        if (member is not null)
        {
            throw new InvalidOperationException(
                $"Entity type {entity.TypeName} has concurrency, and its member '{member}' has the field name '{GraphQLNames.ConcurrencyToken}' the token field takes; rename the member.");
        }
    }

    private static string Rename(TypeOwner first, TypeOwner second)
        => first.Rename == second.Rename ? $"one of them ({first.Rename})" : $"{first.Rename} or {second.Rename}";

    private static List<Navigation> BuildNavigations(
        Entity entity,
        ExposedEntity<EntityProperty, EntityNavigation> exposed,
        Dictionary<ExposedEntity<EntityProperty, EntityNavigation>, Entity> entities)
    {
        var fields = new HashSet<string>(entity.Scalars.Select(s => s.FieldName), StringComparer.Ordinal);
        var result = new List<Navigation>();
        foreach (var navigation in exposed.Navigations)
        {
            var name = navigation.Navigation.Name;
            var field = GraphQLNames.ToCamelCase(name);
            AddField(fields, entity.ClrType.Name, name, field);
            result.Add(new Navigation(name, field, navigation.Descriptor.IsCollection, entities[navigation.Target], navigation.Descriptor));
        }

        return result;
    }

    private Entity BuildEntity(ExposedEntity<EntityProperty, EntityNavigation> exposed)
    {
        var entity = exposed.EntityType.ClrType.Name;
        var scalars = new List<Scalar>();
        var inserts = new List<Scalar>();
        var updates = new List<Scalar>();
        var tokens = ConcurrencyTokens.Of(exposed.EntityType).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in exposed.Properties)
        {
            var scalar = BuildScalar(property);
            AddField(fields, entity, property.Property.Name, scalar.FieldName);
            scalars.Add(scalar);

            // An insert takes neither a concurrency token, which the database or a host hook supplies, nor a value the
            // database always sets; it takes a property with a database default, which applies when the input leaves
            // it out, and one generated on update. An update also leaves out the primary key and every generated
            // property, which the core refuses to change.
            if (property.CanInsert)
            {
                inserts.Add(scalar);
            }

            if (property.CanUpdate)
            {
                updates.Add(scalar);
            }
        }

        var keys = exposed.Keys.Select(k => scalars.Single(s => s.Name == k.Property.Name)).ToList();

        // The adapter passes only Core's entity sets to the exposed-model pass, so the cast cannot fail.
        var set = (EntitySet)exposed.Set;
        return new Entity(set, set.Accept(new AccessBuilder()), keys, scalars, inserts, updates, tokens) { NestedOnly = exposed.NestedOnly };
    }

    private Scalar BuildScalar(ExposedProperty<EntityProperty> exposed)
    {
        // The rules refused every property without a GraphQL scalar or enum, so each one has one here.
        var property = exposed.Property;
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        var enumType = type.IsEnum ? _rules.EnumOf(type)! : null;
        var typeName = enumType?.Name ?? GraphQLScalars.Of(type)!.Name;
        return new Scalar(property.Name, GraphQLNames.ToCamelCase(property.Name), property.ClrType, property.IsNullable, typeName, enumType, exposed.Descriptor);
    }

    private void WarnAboutUnfilterableMembers(List<Entity> entities)
    {
        // The filter inputs have fields of their own (and, or; eq and neq on a reference), which a member cannot take.
        foreach (var entity in entities)
        {
            var referenced = entities.SelectMany(e => e.Navigations).Any(n => !n.IsCollection && n.Target == entity);
            var fields = entity.Scalars.Select(s => s.FieldName).Concat(entity.Navigations.Select(n => n.FieldName));
            foreach (var field in fields)
            {
                if (FilterInputFactory.IsReserved(field, reference: false))
                {
                    Warn($"Field '{field}' of {entity.TypeName} has the name of a field of every filter input; it cannot be filtered on.");
                }
                else if (referenced && FilterInputFactory.IsReserved(field, reference: true))
                {
                    Warn($"Field '{field}' of {entity.TypeName} has the name of a field of {entity.ReferenceFilterTypeName}; it cannot be filtered on through a reference.");
                }
            }
        }
    }

    private void ReserveTypeName(Type clrType)
        => ReserveTypeName(
            clrType,
            clrType.IsEnum ? new TypeOwner($"enum {clrType.Name}", "the enum") : new TypeOwner($"entity type {clrType.Name}", "the entity type"));

    private void ReserveTypeName(Type clrType, TypeOwner owner)
    {
        if (clrType.IsGenericType || !GraphQLNames.IsValid(clrType.Name))
        {
            throw new InvalidOperationException(
                $"The type {TypeNames.Of(clrType)} in the GraphQL schema has a CLR name, {clrType.Name}, that is not a GraphQL name.");
        }

        if (GraphQLNames.Reserved.Contains(clrType.Name))
        {
            throw new InvalidOperationException(
                $"The type {clrType.Name} in the GraphQL schema has the name of a built-in GraphQL type; type names must be unique.");
        }

        if (!_typeNames.TryAdd(clrType.Name, owner))
        {
            var first = _typeNames[clrType.Name];
            throw new InvalidOperationException(
                $"Two types in the GraphQL schema are named {clrType.Name}, {first.What} and {owner.What}; type names must be unique, so rename {Rename(first, owner)}.");
        }
    }

    private void ReserveTypeName(string name, string what, string rename = "the entity set or the type")
    {
        if (GraphQLNames.Reserved.Contains(name))
        {
            throw new InvalidOperationException(
                $"The GraphQL schema names {what} {name}, which is the name of a built-in GraphQL type; rename {rename}.");
        }

        var owner = new TypeOwner(what, rename);
        if (!_typeNames.TryAdd(name, owner))
        {
            var first = _typeNames[name];
            throw new InvalidOperationException(
                $"The GraphQL schema names {what} {name}, which {first.What} already has; rename {Rename(first, owner)}.");
        }
    }

    private void Warn(string warning) => _warnings.Add(warning);

    /// <summary>
    /// What a reserved type name belongs to, named in the message when another type takes the name too.
    /// </summary>
    /// <param name="What">The owner as the message names it, such as <c>entity type Product</c>.</param>
    /// <param name="Rename">What to rename to free the name, such as <c>the record</c>.</param>
    private sealed record TypeOwner(string What, string Rename);

    /// <summary>
    /// Builds the GraphQL access to an entity set at its entity type, once per entity type of the schema.
    /// </summary>
    private sealed class AccessBuilder : IEntitySetVisitor<GraphQLSetAccess>
    {
        /// <inheritdoc/>
        public GraphQLSetAccess Visit<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(EntitySet<T> set)
            where T : class

            // The visit only closes T.
            => new GraphQLSetAccess<T>();
    }
}

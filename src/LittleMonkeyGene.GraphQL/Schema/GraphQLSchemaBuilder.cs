using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using static LittleMonkeyGene.GraphQLSchemaModel;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the entity types of a <see cref="GraphQLSchemaModel"/>, collecting a warning for everything it leaves out.
/// </summary>
internal sealed class GraphQLSchemaBuilder
{
    // RelationalAnnotationNames.ComputedColumnSql; the relational package is not referenced for one name.
    private const string ComputedColumnSqlAnnotation = "Relational:ComputedColumnSql";

    // The collection types the projection can assign a List<T> to.
    private static readonly HashSet<Type> CollectionTypes =
    [
        typeof(List<>), typeof(IList<>), typeof(ICollection<>), typeof(IEnumerable<>), typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>),
    ];

    private readonly IModel _model;
    private readonly IReadOnlyList<GraphQLEntitySet> _sets;
    private readonly Func<Type, string, Type, bool, bool>? _canNavigate;
    private readonly List<string> _warnings = [];
    private readonly List<EnumModel> _enums = [];
    private readonly Dictionary<Type, (EnumModel? Type, string? Problem)> _enumsByClrType = [];
    private readonly HashSet<string> _typeNames = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="GraphQLSchemaBuilder"/> class.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">The entity set descriptors.</param>
    /// <param name="canNavigate">
    /// Tells whether the API can follow a navigation, given the parent type, the name, the target type and whether it
    /// is a collection; a navigation it cannot follow is left out with a warning. <see langword="null"/> accepts all.
    /// </param>
    internal GraphQLSchemaBuilder(
        IModel model,
        IReadOnlyList<GraphQLEntitySet> sets,
        Func<Type, string, Type, bool, bool>? canNavigate)
    {
        _model = model;
        _sets = sets;
        _canNavigate = canNavigate;
    }

    /// <summary>
    /// Gets the warnings collected by <see cref="Build"/>.
    /// </summary>
    internal IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// Gets the enum types met by <see cref="Build"/>.
    /// </summary>
    internal IReadOnlyList<EnumModel> Enums => _enums;

    /// <summary>
    /// Builds the entity types.
    /// </summary>
    /// <returns>The entity types in the schema, in the order of their sets.</returns>
    /// <exception cref="InvalidOperationException">See <see cref="GraphQLSchemaModel.Build"/>.</exception>
    internal IReadOnlyList<Entity> Build()
    {
        var entityTypes = IndexEntityTypes(_model);
        CheckSets(entityTypes);

        // First every entity type, so that navigations can lead to any of them afterwards.
        var entities = new List<(Entity Entity, IEntityType EntityType)>();
        foreach (var set in _sets)
        {
            var entityType = entityTypes[set.ClrType];
            if (entityType.FindPrimaryKey() is not { } key)
            {
                Warn($"Entity type {set.ClrType.Name} has no key; entity set '{set.Name}' is left out.");
                continue;
            }

            if (set.CreateExpression is null)
            {
                Warn($"Entity type {set.ClrType.Name} has no constructor without parameters that the generated code can call, so it cannot be projected; entity set '{set.Name}' is left out.");
                continue;
            }

            ReserveTypeName(set.ClrType);
            entities.Add((BuildEntity(set, entityType, key), entityType));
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
            if (entity.CanInsert)
            {
                ReserveTypeName(entity.InsertInputTypeName, $"the insert input type of entity type {entity.TypeName}");
                ReserveTypeName(entity.InsertPayloadTypeName, $"the insert payload type of entity type {entity.TypeName}");
                CheckPayloadFields(entity);
            }
        }

        // The operation filter input types are named after the scalars and enums the properties have.
        foreach (var typeName in entities.SelectMany(e => e.Entity.Scalars).Select(s => s.TypeName).Distinct(StringComparer.Ordinal))
        {
            ReserveTypeName(GraphQLNames.OperationFilter(typeName), $"the operation filter input type of {typeName}");
        }

        CheckRootFields(entities.Select(e => e.Entity));
        var byClrType = entities.ToDictionary(e => e.Entity.ClrType, e => e.Entity);
        foreach (var (entity, entityType) in entities)
        {
            entity.SetNavigations(BuildNavigations(entity, entityType, byClrType));
        }

        WarnAboutUnfilterableMembers(entities.Select(e => e.Entity).ToList());
        WarnAboutTypesWithoutSet();
        return [.. entities.Select(e => e.Entity)];
    }

    private static Dictionary<Type, IEntityType> IndexEntityTypes(IModel model)
    {
        // Indexed by CLR type rather than FindEntityType(Type), which is not trim-safe. Owned and shared-type entity
        // types can share a CLR type with others; they are reached through their owner instead.
        var index = new Dictionary<Type, IEntityType>();
        foreach (var entityType in model.GetEntityTypes())
        {
            if (!entityType.IsOwned() && !entityType.HasSharedClrType)
            {
                index[entityType.ClrType] = entityType;
            }
        }

        return index;
    }

    private static void CheckType(string entity, string member, Type descriptorType, Type modelType)
    {
        if (descriptorType != modelType)
        {
            throw new InvalidOperationException(
                $"The descriptor of '{member}' of entity type {entity} has type {TypeNames.Of(descriptorType)}, but the EF Core model maps it as {TypeNames.Of(modelType)}.");
        }
    }

    private static bool IsSetByServer(IProperty property)
        => (property.ValueGenerated & ValueGenerated.OnAdd) != 0
            || property.FindAnnotation(ComputedColumnSqlAnnotation)?.Value is not null;

    private static bool IsOwnership(INavigation navigation) => navigation.ForeignKey.IsOwnership && !navigation.IsOnDependent;

    private static bool IsSupportedCollection(Type clrType)
        => clrType.IsGenericType && CollectionTypes.Contains(clrType.GetGenericTypeDefinition());

    private static void AddField(HashSet<string> fields, string entity, string member, string field)
    {
        if (!fields.Add(field))
        {
            throw new InvalidOperationException(
                $"Two members of entity type {entity} have the GraphQL field name '{field}', the second is '{member}'; rename one of them.");
        }
    }

    private static void CheckPayloadFields(Entity entity)
    {
        // The payload holds the key fields and the entity under its lookup field's name.
        if (entity.Keys.FirstOrDefault(k => k.FieldName == entity.LookupField) is { } key)
        {
            throw new InvalidOperationException(
                $"The key property '{key.Name}' of entity type {entity.TypeName} has the field name '{key.FieldName}', which {entity.InsertPayloadTypeName} gives the new {entity.TypeName}; rename the property or the type.");
        }
    }

    private void CheckSets(Dictionary<Type, IEntityType> entityTypes)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var types = new HashSet<Type>();
        foreach (var set in _sets)
        {
            ArgumentNullException.ThrowIfNull(set, "sets");
            if (!names.Add(set.Name))
            {
                throw new InvalidOperationException($"Two entity sets are named '{set.Name}'.");
            }

            if (!types.Add(set.ClrType))
            {
                throw new InvalidOperationException($"Entity type {set.ClrType.Name} has more than one entity set.");
            }

            if (!entityTypes.ContainsKey(set.ClrType))
            {
                throw new InvalidOperationException(
                    $"Entity set '{set.Name}' is for {set.ClrType.Name}, which the EF Core model does not map as an entity type.");
            }

            if (!GraphQLNames.IsValid(set.Name))
            {
                throw new InvalidOperationException($"The name of entity set '{set.Name}' is not a GraphQL name.");
            }
        }
    }

    private Entity BuildEntity(GraphQLEntitySet set, IEntityType entityType, IKey key)
    {
        var entity = entityType.ClrType.Name;
        var scalars = new List<Scalar>();
        var inserts = new List<Scalar>();
        var fields = new HashSet<string>(StringComparer.Ordinal);
        var discriminator = entityType.FindDiscriminatorProperty();
        foreach (var property in entityType.GetProperties())
        {
            // The discriminator is EF's bookkeeping for inheritance, which the schema leaves out.
            if (property == discriminator)
            {
                continue;
            }

            var scalar = BuildScalar(set, property, out var canWrite);
            if (scalar is null)
            {
                continue;
            }

            AddField(fields, entity, property.Name, scalar.FieldName);
            scalars.Add(scalar);
            if (canWrite && !IsSetByServer(property))
            {
                inserts.Add(scalar);
            }
        }

        // Owned types are left out in this version: nothing gives typed access to their members, and the projection
        // would need to build them.
        foreach (var navigation in entityType.GetNavigations().Where(IsOwnership))
        {
            Warn(navigation.IsCollection
                ? $"Owned collection '{navigation.Name}' of entity type {entity} is not supported; it is left out."
                : $"Owned reference '{navigation.Name}' of entity type {entity} is not supported; it is left out.");
        }

        // So are EF complex properties, which GetProperties does not list.
        foreach (var complex in entityType.GetComplexProperties())
        {
            Warn(complex.IsCollection
                ? $"Complex collection '{complex.Name}' of entity type {entity} is not supported; it is left out."
                : $"Complex property '{complex.Name}' of entity type {entity} is not supported; it is left out.");
        }

        var keys = key.Properties.Select(p => scalars.Single(s => s.Name == p.Name)).ToList();
        return new Entity(set, keys, scalars, inserts);
    }

    /// <summary>
    /// Describes a scalar property, or warns and returns <see langword="null"/> when it is left out; a key property that
    /// would be left out makes the build fail instead, because the entity could not be looked up or projected.
    /// </summary>
    private Scalar? BuildScalar(GraphQLEntitySet set, IProperty property, out bool canWrite)
    {
        var entity = property.DeclaringType.ClrType.Name;
        canWrite = false;
        if (set.PropertyDescriptor(property.Name) is not { } descriptor)
        {
            return LeaveOut(
                property,
                "has no descriptor (a shadow property?)",
                $"Property '{property.Name}' of entity type {entity} has no descriptor (a shadow property?); it is left out.");
        }

        canWrite = descriptor.CanWrite;
        CheckType(entity, property.Name, descriptor.ValueType, property.ClrType);
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        EnumModel? enumType = null;
        string? typeName;
        if (type == typeof(DateTime))
        {
            return LeaveOut(
                property,
                $"has type {TypeNames.Of(property.ClrType)}, which the GraphQL schema does not support",
                $"Property '{property.Name}' of entity type {entity} has type {TypeNames.Of(property.ClrType)}, which the GraphQL schema does not support (use DateTimeOffset); it is left out.");
        }
        else if (type.IsEnum)
        {
            (enumType, var problem) = Enum(type);
            if (enumType is null)
            {
                return LeaveOut(
                    property,
                    $"has type {type.Name}, {problem}",
                    $"Property '{property.Name}' of entity type {entity} has type {type.Name}, {problem}; it is left out.");
            }

            typeName = enumType.Name;
        }
        else if ((typeName = GraphQLNames.ScalarOf(type)) is null)
        {
            return LeaveOut(
                property,
                $"has type {TypeNames.Of(property.ClrType)}, which has no GraphQL scalar",
                $"Property '{property.Name}' of entity type {entity} has type {TypeNames.Of(property.ClrType)}, which has no GraphQL scalar; it is left out.");
        }

        if (!descriptor.CanProject)
        {
            return LeaveOut(
                property,
                "has no setter, so it cannot be projected",
                $"Property '{property.Name}' of entity type {entity} has no setter, so it cannot be projected; it is left out.");
        }

        if (!GraphQLNames.IsValid(property.Name))
        {
            return LeaveOut(
                property,
                "is not a GraphQL name",
                $"Property '{property.Name}' of entity type {entity} is not a GraphQL name; it is left out.");
        }

        return new Scalar(property.Name, GraphQLNames.ToCamelCase(property.Name), property.ClrType, property.IsNullable, typeName, enumType, descriptor);
    }

    private Scalar? LeaveOut(IProperty property, string keyProblem, string warning)
    {
        if (property.IsPrimaryKey())
        {
            throw new InvalidOperationException(
                $"The key of entity type {property.DeclaringType.ClrType.Name} includes property '{property.Name}', which {keyProblem}, so the entity cannot be looked up or projected.");
        }

        Warn(warning);
        return null;
    }

    private (EnumModel? Type, string? Problem) Enum(Type clrType)
    {
        if (_enumsByClrType.TryGetValue(clrType, out var known))
        {
            return known;
        }

        (EnumModel? Type, string? Problem) result;
        var names = System.Enum.GetNames(clrType);
        var values = names.Select(n => (Name: GraphQLNames.ToEnumValue(n), ClrName: n)).ToList();
        if (clrType.IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            result = (null, "a flags enum, which a GraphQL enum cannot represent");
        }
        else if (names.Length == 0)
        {
            result = (null, "an enum without members, which a GraphQL enum cannot represent");
        }
        else if (values.DistinctBy(v => v.Name, StringComparer.Ordinal).Count() < values.Count)
        {
            result = (null, "whose members do not have distinct GraphQL names");
        }
        else
        {
            ReserveTypeName(clrType);
            var enumType = new EnumModel(clrType.Name, clrType, values);
            _enums.Add(enumType);
            result = (enumType, null);
        }

        _enumsByClrType[clrType] = result;
        return result;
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

        if (!_typeNames.Add(clrType.Name))
        {
            throw new InvalidOperationException($"Two types in the GraphQL schema are named {clrType.Name}; type names must be unique.");
        }
    }

    private void ReserveTypeName(string name, string what)
    {
        if (GraphQLNames.Reserved.Contains(name) || !_typeNames.Add(name))
        {
            throw new InvalidOperationException(
                $"The GraphQL schema names {what} {name}, which another type of the schema already has; rename the entity set or the type.");
        }
    }

    private void CheckRootFields(IEnumerable<Entity> entities)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            foreach (var field in new[] { entity.ListField, entity.LookupField })
            {
                if (!fields.TryAdd(field, entity.Set.Name))
                {
                    throw new InvalidOperationException(
                        $"The root field '{field}' of entity set '{fields[field]}' and the root field '{field}' of entity set '{entity.Set.Name}' have the same name; rename a set or an entity type.");
                }
            }
        }
    }

    private List<Navigation> BuildNavigations(Entity entity, IEntityType entityType, Dictionary<Type, Entity> entities)
    {
        var name = entity.ClrType.Name;
        var fields = new HashSet<string>(entity.Scalars.Select(s => s.FieldName), StringComparer.Ordinal);
        var result = new List<Navigation>();
        IEnumerable<INavigationBase> navigations = entityType.GetNavigations().Where(n => !IsOwnership(n));
        foreach (var navigation in navigations.Concat(entityType.GetSkipNavigations()))
        {
            if (entity.Set.NavigationDescriptor(navigation.Name) is not { } descriptor)
            {
                Warn($"Navigation '{navigation.Name}' of entity type {name} has no descriptor; it is left out.");
                continue;
            }

            var (targetType, isCollection) = (descriptor.TargetType, descriptor.IsCollection);

            CheckType(name, navigation.Name, targetType, navigation.TargetEntityType.ClrType);
            if (isCollection != navigation.IsCollection)
            {
                throw new InvalidOperationException(
                    $"The descriptor of navigation '{navigation.Name}' of entity type {name} disagrees with the EF Core model about whether it is a collection.");
            }

            if (_canNavigate is not null && !_canNavigate(entity.ClrType, navigation.Name, targetType, isCollection))
            {
                // A query through it would fail in the guard, so it is left out rather than answered with an error.
                Warn($"Navigation '{navigation.Name}' of entity type {name} is not registered in the API model; it is left out.");
                continue;
            }

            if (isCollection && !IsSupportedCollection(navigation.ClrType))
            {
                Warn($"Navigation '{navigation.Name}' of entity type {name} has type {TypeNames.Of(navigation.ClrType)}, which the projection cannot build (use List<T>, IList<T>, ICollection<T>, IEnumerable<T>, IReadOnlyList<T> or IReadOnlyCollection<T>); it is left out.");
                continue;
            }

            if (!descriptor.CanProject)
            {
                Warn($"Navigation '{navigation.Name}' of entity type {name} has no setter, so it cannot be projected; it is left out.");
                continue;
            }

            if (!entities.TryGetValue(targetType, out var target))
            {
                Warn($"Navigation '{navigation.Name}' of entity type {name} leads to {targetType.Name}, which is not in the GraphQL schema; it is left out.");
                continue;
            }

            if (!GraphQLNames.IsValid(navigation.Name))
            {
                Warn($"Navigation '{navigation.Name}' of entity type {name} is not a GraphQL name; it is left out.");
                continue;
            }

            var field = GraphQLNames.ToCamelCase(navigation.Name);
            AddField(fields, name, navigation.Name, field);
            result.Add(new Navigation(navigation.Name, field, isCollection, target, descriptor));
        }

        return result;
    }

    private void WarnAboutTypesWithoutSet()
    {
        var withSet = _sets.Select(s => s.ClrType).ToHashSet();
        foreach (var entityType in _model.GetEntityTypes())
        {
            if (entityType.IsOwned() || entityType.HasSharedClrType || withSet.Contains(entityType.ClrType))
            {
                continue;
            }

            Warn(entityType.BaseType is { } baseType
                ? $"Entity type {entityType.ClrType.Name} derives from {baseType.ClrType.Name} and has no entity set of its own; it is left out, and its rows are returned as {baseType.ClrType.Name}."
                : $"Entity type {entityType.ClrType.Name} has no entity set; it is left out.");
        }
    }

    private void Warn(string warning) => _warnings.Add(warning);
}

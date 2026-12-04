using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the EDM model from EF Core's <see cref="IModel"/> and the generated entity set descriptors. The EF model
/// decides the shape (keys, ignored properties); the descriptors supply the typed access, and whatever has no
/// descriptor or no EDM equivalent, owned types and complex properties included, is left out with a warning.
/// </summary>
internal sealed class EdmModelFactory
{
    private const string DefaultNamespace = "Default";
    private const string ContainerName = "Container";

    // RelationalAnnotationNames.ComputedColumnSql; the relational package is not referenced for one name.
    private const string ComputedColumnSqlAnnotation = "Relational:ComputedColumnSql";

    private readonly EdmModel _edm = new();
    private readonly string _namespace;
    private readonly EdmTypes _types;
    private readonly List<string> _warnings = [];
    private readonly Dictionary<string, HashSet<string>> _exposed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _setByServer = new(StringComparer.Ordinal);
    private readonly HashSet<string> _typeNames = new(StringComparer.Ordinal);
    private readonly Func<Type, string, Type, bool, bool>? _canNavigate;

    private EdmModelFactory(string schemaNamespace, Func<Type, string, Type, bool, bool>? canNavigate)
    {
        _namespace = schemaNamespace;
        _canNavigate = canNavigate;
        _types = new EdmTypes(_edm, schemaNamespace, ReserveName);
    }

    /// <summary>
    /// Builds the EDM model.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">The entity set descriptors, one per <c>DbSet</c>.</param>
    /// <param name="logger">Receives one warning per thing left out of the model.</param>
    /// <param name="schemaNamespace">The EDM namespace, normally the context's CLR namespace; <c>Default</c> if none.</param>
    /// <param name="canNavigate">
    /// Tells whether the API can follow a navigation, given the parent type, the name, the target type and whether it
    /// is a collection; a navigation it cannot follow is left out with a warning. <see langword="null"/> accepts all.
    /// </param>
    /// <returns>The model and the sets it exposes.</returns>
    /// <exception cref="InvalidOperationException">
    /// A descriptor does not match the EF model, or a key property has no descriptor or no EDM type.
    /// </exception>
    internal static ODataSchema Build(
        IModel model,
        IReadOnlyList<ODataEntitySet> sets,
        ILogger logger,
        string? schemaNamespace = null,
        Func<Type, string, Type, bool, bool>? canNavigate = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(logger);

        var factory = new EdmModelFactory(string.IsNullOrEmpty(schemaNamespace) ? DefaultNamespace : schemaNamespace, canNavigate);
        var schema = factory.Build(model, sets);
        foreach (var warning in schema.Warnings)
        {
            ODataLog.ModelWarning(logger, warning);
        }

        return schema;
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

    private static void CheckSets(IReadOnlyList<ODataEntitySet> sets, Dictionary<Type, IEntityType> entityTypes)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var types = new HashSet<Type>();
        foreach (var set in sets)
        {
            ArgumentNullException.ThrowIfNull(set, nameof(sets));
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
        }
    }

    private static void CheckType(string entity, string member, Type descriptorType, Type modelType)
    {
        if (descriptorType != modelType)
        {
            throw new InvalidOperationException(
                $"The descriptor of '{member}' of entity type {entity} has type {TypeNames.Of(descriptorType)}, but the EF Core model maps it as {TypeNames.Of(modelType)}.");
        }
    }

    /// <summary>
    /// A reference is always optional in the EDM, even over a required foreign key: the target's filters can hide it,
    /// and the service then answers it as missing (<c>null</c>, or <c>204</c> for the navigation itself).
    /// </summary>
    private static EdmMultiplicity Multiplicity(INavigationBase navigation)
        => navigation.IsCollection ? EdmMultiplicity.Many : EdmMultiplicity.ZeroOrOne;

    private static bool IsSetByServer(IProperty property)
        => (property.ValueGenerated & ValueGenerated.OnAdd) != 0
            || property.FindAnnotation(ComputedColumnSqlAnnotation)?.Value is not null;

    private static void Add(Dictionary<string, HashSet<string>> members, ODataEntitySet set, string member)
    {
        if (!members.TryGetValue(set.Name, out var names))
        {
            members[set.Name] = names = new HashSet<string>(StringComparer.Ordinal);
        }

        names.Add(member);
    }

    private static bool IsOwnership(INavigation navigation) => navigation.ForeignKey.IsOwnership && !navigation.IsOnDependent;

    private ODataSchema Build(IModel model, IReadOnlyList<ODataEntitySet> sets)
    {
        var entityTypes = IndexEntityTypes(model);
        CheckSets(sets, entityTypes);

        var container = new EdmEntityContainer(_namespace, ContainerName);
        _edm.AddElement(container);

        // First every entity type and set, so that navigations can be bound to any of them afterwards.
        var exposed = new List<(ODataEntitySet Set, IEntityType EntityType, EdmEntityType EdmType, EdmEntitySet EdmSet)>();
        foreach (var set in sets)
        {
            var entityType = entityTypes[set.ClrType];
            if (entityType.FindPrimaryKey() is not { } key)
            {
                Warn($"Entity type {entityType.ClrType.Name} has no key; entity set '{set.Name}' is left out.");
                continue;
            }

            var edmType = new EdmEntityType(_namespace, ReserveName(entityType.ClrType));
            _edm.AddElement(edmType);
            AddProperties(set, entityType, key, edmType);
            exposed.Add((set, entityType, edmType, container.AddEntitySet(set.Name, edmType)));
        }

        var edmSets = exposed.ToDictionary(e => e.Set.ClrType, e => e.EdmSet);
        foreach (var (set, entityType, edmType, edmSet) in exposed)
        {
            AddNavigations(set, entityType, edmType, edmSet, edmSets);
        }

        WarnAboutTypesWithoutSet(model, sets);
        return new ODataSchema(_edm, [.. exposed.Select(e => e.Set)], _exposed, _setByServer, [.. _warnings]);
    }

    private void AddProperties(ODataEntitySet set, IEntityType entityType, IKey key, EdmEntityType edmType)
    {
        var entity = entityType.ClrType.Name;
        var structural = new Dictionary<string, EdmStructuralProperty>(StringComparer.Ordinal);
        var discriminator = entityType.FindDiscriminatorProperty();
        foreach (var property in entityType.GetProperties())
        {
            // The discriminator is EF's bookkeeping for inheritance, which the EDM model leaves out.
            if (property == discriminator)
            {
                continue;
            }

            var isKey = property.IsPrimaryKey();
            if (!set.TryGetPropertyType(property.Name, out var descriptorType))
            {
                if (isKey)
                {
                    throw new InvalidOperationException(
                        $"The key of entity type {entity} includes property '{property.Name}', which has no descriptor (a shadow property?), so the entity cannot be addressed.");
                }

                Warn($"Property '{property.Name}' of entity type {entity} has no descriptor (a shadow property?); it is left out.");
                continue;
            }

            CheckType(entity, property.Name, descriptorType, property.ClrType);
            if (_types.Reference(property.ClrType, property.IsNullable) is not { } type)
            {
                if (isKey)
                {
                    throw new InvalidOperationException(
                        $"The key of entity type {entity} includes property '{property.Name}' of type {TypeNames.Of(property.ClrType)}, which has no EDM type.");
                }

                Warn($"Property '{property.Name}' of entity type {entity} has type {TypeNames.Of(property.ClrType)}, which has no EDM type; it is left out.");
                continue;
            }

            structural[property.Name] = edmType.AddStructuralProperty(property.Name, type);
            Expose(set, property.Name);
            if (IsSetByServer(property))
            {
                Add(_setByServer, set, property.Name);
            }
        }

        edmType.AddKeys(key.Properties.Select(p => structural[p.Name]));

        // Owned types are left out in this version: nothing gives typed access to their members.
        foreach (var navigation in entityType.GetNavigations().Where(IsOwnership))
        {
            WarnOwned(entity, navigation);
        }

        // So are EF complex properties, which GetProperties does not list.
        foreach (var complex in entityType.GetComplexProperties())
        {
            Warn(complex.IsCollection
                ? $"Complex collection '{complex.Name}' of entity type {entity} is not supported; it is left out."
                : $"Complex property '{complex.Name}' of entity type {entity} is not supported; it is left out.");
        }
    }

    private void WarnOwned(string entity, INavigation navigation)
        => Warn(navigation.IsCollection
            ? $"Owned collection '{navigation.Name}' of entity type {entity} is not supported; it is left out."
            : $"Owned reference '{navigation.Name}' of entity type {entity} is not supported; it is left out.");

    private void AddNavigations(
        ODataEntitySet set,
        IEntityType entityType,
        EdmEntityType edmType,
        EdmEntitySet edmSet,
        Dictionary<Type, EdmEntitySet> edmSets)
    {
        var entity = entityType.ClrType.Name;
        IEnumerable<INavigationBase> navigations = entityType.GetNavigations().Where(n => !IsOwnership(n));
        foreach (var navigation in navigations.Concat(entityType.GetSkipNavigations()))
        {
            if (!set.TryGetNavigation(navigation.Name, out var targetType, out var isCollection))
            {
                Warn($"Navigation '{navigation.Name}' of entity type {entity} has no descriptor; it is left out.");
                continue;
            }

            CheckType(entity, navigation.Name, targetType, navigation.TargetEntityType.ClrType);
            if (isCollection != navigation.IsCollection)
            {
                throw new InvalidOperationException(
                    $"The descriptor of navigation '{navigation.Name}' of entity type {entity} disagrees with the EF Core model about whether it is a collection.");
            }

            if (_canNavigate is not null && !_canNavigate(entityType.ClrType, navigation.Name, targetType, isCollection))
            {
                // A query through it would fail in the guard, so it is left out rather than answered with 500.
                Warn($"Navigation '{navigation.Name}' of entity type {entity} is not registered in the API model; it is left out.");
                continue;
            }

            if (!edmSets.TryGetValue(targetType, out var targetSet))
            {
                Warn($"Navigation '{navigation.Name}' of entity type {entity} leads to {targetType.Name}, which has no entity set; it is left out.");
                continue;
            }

            var edmNavigation = edmType.AddUnidirectionalNavigation(new EdmNavigationPropertyInfo
            {
                Name = navigation.Name,
                Target = targetSet.EntityType,
                TargetMultiplicity = Multiplicity(navigation),
            });
            edmSet.AddNavigationTarget(edmNavigation, targetSet);
            Expose(set, navigation.Name);
        }
    }

    private void WarnAboutTypesWithoutSet(IModel model, IReadOnlyList<ODataEntitySet> sets)
    {
        var withSet = sets.Select(s => s.ClrType).ToHashSet();
        foreach (var entityType in model.GetEntityTypes())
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

    private string ReserveName(Type clrType)
    {
        if (clrType.IsGenericType)
        {
            throw new InvalidOperationException(
                $"The type {TypeNames.Of(clrType)} in the OData model is generic; its CLR name {clrType.Name} is not an EDM identifier.");
        }

        if (string.Equals(clrType.Name, ContainerName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The type {clrType.Name} in the OData model has the name of the EDM entity container; schema element names must be unique within the namespace.");
        }

        return _typeNames.Add(clrType.Name)
            ? clrType.Name
            : throw new InvalidOperationException(
                $"Two types in the OData model are named {clrType.Name}; EDM type names must be unique within the namespace.");
    }

    private void Expose(ODataEntitySet set, string member) => Add(_exposed, set, member);

    private void Warn(string warning) => _warnings.Add(warning);
}

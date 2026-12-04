using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the EDM model from EF Core's <see cref="IModel"/> and the generated entity set descriptors. The EF model
/// decides the shape (keys, owned types, ignored properties); the descriptors supply the typed access, and whatever
/// has no descriptor or no EDM equivalent is left out with a warning.
/// </summary>
internal sealed class EdmModelFactory
{
    private const string DefaultNamespace = "Default";
    private const string ContainerName = "Container";

    private readonly EdmModel _edm = new();
    private readonly string _namespace;
    private readonly EdmTypes _types;
    private readonly List<string> _warnings = [];
    private readonly Dictionary<Type, EdmComplexType> _complexTypes = [];
    private readonly HashSet<string> _typeNames = new(StringComparer.Ordinal);

    private EdmModelFactory(string schemaNamespace)
    {
        _namespace = schemaNamespace;
        _types = new EdmTypes(_edm, schemaNamespace, ReserveName);
    }

    /// <summary>
    /// Builds the EDM model.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">The entity set descriptors, one per <c>DbSet</c>.</param>
    /// <param name="logger">Receives one warning per thing left out of the model.</param>
    /// <param name="schemaNamespace">The EDM namespace, normally the context's CLR namespace; <c>Default</c> if none.</param>
    /// <returns>The model and the sets it exposes.</returns>
    /// <exception cref="InvalidOperationException">
    /// A descriptor does not match the EF model, or a key property has no descriptor or no EDM type.
    /// </exception>
    internal static ODataSchema Build(IModel model, IReadOnlyList<ODataEntitySet> sets, ILogger logger, string? schemaNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(logger);

        var factory = new EdmModelFactory(string.IsNullOrEmpty(schemaNamespace) ? DefaultNamespace : schemaNamespace);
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
                $"The descriptor of '{member}' of entity type {entity} has type {descriptorType.Name}, but the EF Core model maps it as {modelType.Name}.");
        }
    }

    private static EdmMultiplicity Multiplicity(INavigationBase navigation)
        => navigation.IsCollection
            ? EdmMultiplicity.Many
            : navigation is INavigation { IsOnDependent: true, ForeignKey.IsRequired: true }
                ? EdmMultiplicity.One
                : EdmMultiplicity.ZeroOrOne;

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
        return new ODataSchema(_edm, [.. exposed.Select(e => e.Set)], [.. _warnings]);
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
                        $"The key of entity type {entity} includes property '{property.Name}' of type {property.ClrType.Name}, which has no EDM type.");
                }

                Warn($"Property '{property.Name}' of entity type {entity} has type {property.ClrType.Name}, which has no EDM type; it is left out.");
                continue;
            }

            structural[property.Name] = edmType.AddStructuralProperty(property.Name, type);
        }

        edmType.AddKeys(key.Properties.Select(p => structural[p.Name]));

        foreach (var navigation in entityType.GetNavigations().Where(IsOwnership))
        {
            AddOwned(set, entity, navigation, edmType);
        }
    }

    private void AddOwned(ODataEntitySet set, string entity, INavigation navigation, EdmEntityType edmType)
    {
        if (navigation.IsCollection)
        {
            Warn($"Owned collection '{navigation.Name}' of entity type {entity} is not supported; it is left out.");
            return;
        }

        if (!set.TryGetPropertyType(navigation.Name, out var descriptorType))
        {
            Warn($"Owned reference '{navigation.Name}' of entity type {entity} has no descriptor; it is left out.");
            return;
        }

        CheckType(entity, navigation.Name, descriptorType, navigation.ClrType);
        var complexType = ComplexType(navigation.TargetEntityType);
        edmType.AddStructuralProperty(
            navigation.Name,
            new EdmComplexTypeReference(complexType, isNullable: !navigation.ForeignKey.IsRequiredDependent));
    }

    private EdmComplexType ComplexType(IEntityType owned)
    {
        if (_complexTypes.TryGetValue(owned.ClrType, out var known))
        {
            return known;
        }

        var complexType = new EdmComplexType(_namespace, ReserveName(owned.ClrType));
        _complexTypes[owned.ClrType] = complexType;
        _edm.AddElement(complexType);

        var name = owned.ClrType.Name;
        foreach (var property in owned.GetProperties())
        {
            if (property.IsShadowProperty())
            {
                // The key an owned type shares with its owner is EF's bookkeeping, not part of the value.
                if (!property.IsPrimaryKey() && !property.IsForeignKey())
                {
                    Warn($"Property '{property.Name}' of owned type {name} is a shadow property; it is left out.");
                }

                continue;
            }

            if (_types.Reference(property.ClrType, property.IsNullable) is not { } type)
            {
                Warn($"Property '{property.Name}' of owned type {name} has type {property.ClrType.Name}, which has no EDM type; it is left out.");
                continue;
            }

            complexType.AddStructuralProperty(property.Name, type);
        }

        foreach (var navigation in owned.GetNavigations().Where(IsOwnership))
        {
            if (navigation.IsCollection)
            {
                Warn($"Owned collection '{navigation.Name}' of owned type {name} is not supported; it is left out.");
                continue;
            }

            complexType.AddStructuralProperty(
                navigation.Name,
                new EdmComplexTypeReference(ComplexType(navigation.TargetEntityType), isNullable: !navigation.ForeignKey.IsRequiredDependent));
        }

        return complexType;
    }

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
        => _typeNames.Add(clrType.Name)
            ? clrType.Name
            : throw new InvalidOperationException(
                $"Two types in the OData model are named {clrType.Name}; EDM type names must be unique within the namespace.");

    private void Warn(string warning) => _warnings.Add(warning);
}

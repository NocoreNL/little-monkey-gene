using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Walks the EF Core model once for an adapter: which sets, properties and navigations its descriptors can expose,
/// with one warning for everything it leaves out. The EF model decides the shape (keys, ignored properties); the
/// descriptors supply the typed access; the adapter's <see cref="ExposureRules{TProperty, TNavigation}"/> say what its
/// protocol cannot represent.
/// </summary>
internal static class ExposedModelBuilder
{
    // RelationalAnnotationNames.ComputedColumnSql; the relational package is not referenced for one name.
    private const string ComputedColumnSqlAnnotation = "Relational:ComputedColumnSql";

    /// <summary>
    /// Builds the exposed model.
    /// </summary>
    /// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
    /// <typeparam name="TNavigation">The adapter's navigation descriptor type.</typeparam>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">The entity set descriptors, one per <c>DbSet</c>.</param>
    /// <param name="rules">What the adapter's protocol cannot expose.</param>
    /// <param name="canNavigate">
    /// Tells whether the API can follow a navigation, given the parent type, the name, the target type and whether it
    /// is a collection; a navigation it cannot follow is left out with a warning. <see langword="null"/> accepts all.
    /// </param>
    /// <param name="configured">
    /// The API model whose configuration applies: its hidden sets, the navigations it omits and the properties it hides
    /// are left out without a warning, and its nested-only sets are marked. <see langword="null"/> applies no
    /// configuration.
    /// </param>
    /// <returns>The exposed entities and the warnings.</returns>
    /// <exception cref="InvalidOperationException">
    /// The sets do not fit the EF model, a descriptor does not match it, or a key property is refused or hidden.
    /// </exception>
    internal static ExposedModel<TProperty, TNavigation> Build<TProperty, TNavigation>(
        IModel model,
        IReadOnlyList<IEntitySetDescriptor<TProperty, TNavigation>> sets,
        ExposureRules<TProperty, TNavigation> rules,
        Func<Type, string, Type, bool, bool>? canNavigate,
        ApiModel? configured = null)
        where TProperty : class, IPropertyDescriptor
        where TNavigation : class, INavigationDescriptor
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(rules);

        var warnings = new List<string>();
        var entityTypes = IndexEntityTypes(model);
        CheckSets(sets, entityTypes, rules);

        // First every entity, so that navigations can lead to any of them afterwards.
        var omissions = configured?.ConfiguredOmissions ?? ConfiguredOmissions.None;
        var entities = new List<ExposedEntity<TProperty, TNavigation>>();
        foreach (var set in sets)
        {
            // The configuration hides it, which is no fault to warn about.
            if (omissions.IsHidden(set.ClrType))
            {
                continue;
            }

            var entityType = entityTypes[set.ClrType];
            if (entityType.FindPrimaryKey() is not { } key)
            {
                warnings.Add($"Entity type {set.ClrType.Name} has no key; entity set '{set.Name}' is left out.");
                continue;
            }

            if (rules.RefuseSet(set) is { } refusal)
            {
                warnings.Add(refusal);
                continue;
            }

            entities.Add(BuildEntity(set, entityType, key, configured?.IsNestedOnly(set.ClrType) == true, omissions, rules, warnings));
        }

        var byClrType = entities.ToDictionary(e => e.Set.ClrType);
        foreach (var entity in entities)
        {
            entity.SetNavigations(BuildNavigations(entity, byClrType, rules, canNavigate, omissions, warnings));
        }

        WarnAboutTypesWithoutSet(model, sets, omissions, warnings);
        return new ExposedModel<TProperty, TNavigation>(entities, warnings);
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

    private static void CheckSets<TProperty, TNavigation>(
        IReadOnlyList<IEntitySetDescriptor<TProperty, TNavigation>> sets,
        Dictionary<Type, IEntityType> entityTypes,
        ExposureRules<TProperty, TNavigation> rules)
        where TProperty : class, IPropertyDescriptor
        where TNavigation : class, INavigationDescriptor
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

            rules.CheckSet(set);
        }
    }

    private static ExposedEntity<TProperty, TNavigation> BuildEntity<TProperty, TNavigation>(
        IEntitySetDescriptor<TProperty, TNavigation> set,
        IEntityType entityType,
        IKey key,
        bool nestedOnly,
        ConfiguredOmissions omissions,
        ExposureRules<TProperty, TNavigation> rules,
        List<string> warnings)
        where TProperty : class, IPropertyDescriptor
        where TNavigation : class, INavigationDescriptor
    {
        var entity = entityType.ClrType.Name;
        var properties = new List<ExposedProperty<TProperty>>();
        var discriminator = entityType.FindDiscriminatorProperty();
        foreach (var property in entityType.GetProperties())
        {
            // The discriminator is EF's bookkeeping for inheritance, which neither protocol exposes.
            if (property == discriminator)
            {
                continue;
            }

            // Hidden by the configuration: left out as configured, before its descriptor is looked up. A key cannot be
            // left out; the startup validation refuses hiding one, but this model may be built before it runs.
            if (omissions.HidesProperty(entityType.ClrType, property.Name))
            {
                if (property.IsPrimaryKey())
                {
                    throw new InvalidOperationException(
                        $"ConfigureApi hides property '{property.Name}' of entity type {entity}, which is part of its key.");
                }

                continue;
            }

            var descriptor = set.Property(property.Name);
            string? problem;
            if (descriptor is null)
            {
                problem = "has no descriptor (a shadow property?)";
            }
            else
            {
                CheckType(entity, property.Name, descriptor.ValueType, property.ClrType);
                problem = rules.RefuseProperty(property, descriptor);
            }

            if (problem is not null)
            {
                // Without its whole key an entity can be neither addressed nor projected, so that is an error.
                if (property.IsPrimaryKey())
                {
                    throw new InvalidOperationException(
                        $"The key of entity type {entity} includes property '{property.Name}', which {problem}, so {rules.KeyConsequence}.");
                }

                warnings.Add($"Property '{property.Name}' of entity type {entity} {problem}; it is left out.");
                continue;
            }

            properties.Add(new ExposedProperty<TProperty>(property, descriptor!, property.IsPrimaryKey(), IsSetByServer(property)));
        }

        // Owned types are left out in this version: nothing gives typed access to their members.
        foreach (var navigation in entityType.GetNavigations().Where(IsOwnership))
        {
            warnings.Add(navigation.IsCollection
                ? $"Owned collection '{navigation.Name}' of entity type {entity} is not supported; it is left out."
                : $"Owned reference '{navigation.Name}' of entity type {entity} is not supported; it is left out.");
        }

        // So are EF complex properties, which GetProperties does not list.
        foreach (var complex in entityType.GetComplexProperties())
        {
            warnings.Add(complex.IsCollection
                ? $"Complex collection '{complex.Name}' of entity type {entity} is not supported; it is left out."
                : $"Complex property '{complex.Name}' of entity type {entity} is not supported; it is left out.");
        }

        var keys = key.Properties.Select(k => properties.Single(p => p.Property == k)).ToList();
        return new ExposedEntity<TProperty, TNavigation>(set, entityType, properties, keys) { NestedOnly = nestedOnly };
    }

    private static List<ExposedNavigation<TProperty, TNavigation>> BuildNavigations<TProperty, TNavigation>(
        ExposedEntity<TProperty, TNavigation> entity,
        Dictionary<Type, ExposedEntity<TProperty, TNavigation>> entities,
        ExposureRules<TProperty, TNavigation> rules,
        Func<Type, string, Type, bool, bool>? canNavigate,
        ConfiguredOmissions omissions,
        List<string> warnings)
        where TProperty : class, IPropertyDescriptor
        where TNavigation : class, INavigationDescriptor
    {
        var name = entity.EntityType.ClrType.Name;
        var result = new List<ExposedNavigation<TProperty, TNavigation>>();
        IEnumerable<INavigationBase> navigations = entity.EntityType.GetNavigations().Where(n => !IsOwnership(n));
        foreach (var navigation in navigations.Concat(entity.EntityType.GetSkipNavigations()))
        {
            if (omissions.OmitsNavigation(entity.EntityType.ClrType, navigation.Name, navigation.TargetEntityType.ClrType))
            {
                // Hidden by the configuration, or leading to or from a hidden type: left out as configured, before its
                // descriptor is looked up, since one to a type without a set has none.
                continue;
            }

            if (entity.Set.Navigation(navigation.Name) is not { } descriptor)
            {
                warnings.Add($"Navigation '{navigation.Name}' of entity type {name} has no descriptor; it is left out.");
                continue;
            }

            var (targetType, isCollection) = (descriptor.TargetType, descriptor.IsCollection);
            CheckType(name, navigation.Name, targetType, navigation.TargetEntityType.ClrType);
            if (isCollection != navigation.IsCollection)
            {
                throw new InvalidOperationException(
                    $"The descriptor of navigation '{navigation.Name}' of entity type {name} disagrees with the EF Core model about whether it is a collection.");
            }

            if (canNavigate is not null && !canNavigate(entity.EntityType.ClrType, navigation.Name, targetType, isCollection))
            {
                // A query through it would fail in the guard, so it is left out rather than answered with an error.
                warnings.Add($"Navigation '{navigation.Name}' of entity type {name} is not registered in the API model; it is left out.");
                continue;
            }

            if (rules.RefuseNavigation(navigation, descriptor) is { } problem)
            {
                warnings.Add($"Navigation '{navigation.Name}' of entity type {name} {problem}; it is left out.");
                continue;
            }

            if (!entities.TryGetValue(targetType, out var target))
            {
                warnings.Add($"Navigation '{navigation.Name}' of entity type {name} leads to {targetType.Name}, {rules.MissingTarget}; it is left out.");
                continue;
            }

            result.Add(new ExposedNavigation<TProperty, TNavigation>(navigation, descriptor, target));
        }

        return result;
    }

    private static void WarnAboutTypesWithoutSet<TProperty, TNavigation>(
        IModel model,
        IReadOnlyList<IEntitySetDescriptor<TProperty, TNavigation>> sets,
        ConfiguredOmissions omissions,
        List<string> warnings)
        where TProperty : class, IPropertyDescriptor
        where TNavigation : class, INavigationDescriptor
    {
        var withSet = sets.Select(s => s.ClrType).ToHashSet();
        foreach (var entityType in model.GetEntityTypes())
        {
            if (entityType.IsOwned() || entityType.HasSharedClrType || withSet.Contains(entityType.ClrType))
            {
                continue;
            }

            // A derived type of a hidden hierarchy is hidden with it.
            if (entityType.GetAllBaseTypes().Any(b => omissions.IsHidden(b.ClrType)))
            {
                continue;
            }

            warnings.Add(entityType.BaseType is { } baseType
                ? $"Entity type {entityType.ClrType.Name} derives from {baseType.ClrType.Name} and has no entity set of its own; it is left out, and its rows are returned as {baseType.ClrType.Name}."
                : $"Entity type {entityType.ClrType.Name} has no entity set; it is left out.");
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
    /// Decides whether the database always sets a property's value on insert, so that an insert takes none: a key it
    /// generates, or a property it generates on insert and update or computes. A property it generates only on insert
    /// that is not a key has a database default, which applies when the insert gives no value; one it generates only
    /// on update takes the insert's value.
    /// </summary>
    private static bool IsSetByServer(IProperty property)
        => (property.IsPrimaryKey() && (property.ValueGenerated & ValueGenerated.OnAdd) != 0)
            || (property.ValueGenerated & ValueGenerated.OnAddOrUpdate) == ValueGenerated.OnAddOrUpdate
            || property.FindAnnotation(ComputedColumnSqlAnnotation)?.Value is not null;

    private static bool IsOwnership(INavigation navigation) => navigation.ForeignKey.IsOwnership && !navigation.IsOnDependent;
}

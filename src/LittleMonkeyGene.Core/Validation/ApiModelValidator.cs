using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// Checks the hook table against the real Entity Framework Core model. Generated wiring is derived from source
/// code, which cannot see configuration done in <c>OnModelCreating</c>; this check closes that gap at startup.
/// </summary>
public static class ApiModelValidator
{
    /// <summary>
    /// Validates the hook table and reports every fault at once.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="efModel">The model of the database context the API is served from.</param>
    /// <exception cref="ApiModelValidationException">The hook table does not match the model.</exception>
    public static void Validate(ApiModel model, IModel efModel) => Validate(model, efModel, logger: null);

    /// <summary>
    /// Validates the hook table and reports every fault at once. When it passes, every operation without an
    /// <see cref="IAuthorize{T}"/> of its own is logged once, as a warning: it is allowed to every caller the bound
    /// type allows. So is every hook class a referenced assembly lists that matches no entity of the context, as
    /// information.
    /// </summary>
    /// <param name="model">The hook table.</param>
    /// <param name="efModel">The model of the database context the API is served from.</param>
    /// <param name="logger">The logger of the host's startup, or <see langword="null"/> to log nothing.</param>
    /// <exception cref="ApiModelValidationException">The hook table does not match the model.</exception>
    public static void Validate(ApiModel model, IModel efModel, ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(efModel);

        // IModel.FindEntityType(Type) demands trimming annotations on the type; matching CLR types of the model's
        // own entity types needs none.
        var entityTypes = new Dictionary<Type, IEntityType>();
        foreach (var entityType in efModel.GetEntityTypes())
        {
            entityTypes.TryAdd(entityType.ClrType, entityType);
        }

        var errors = new List<string>();
        foreach (var entity in model.Entities.OrderBy(e => e.SetName, StringComparer.Ordinal))
        {
            if (!entityTypes.ContainsKey(entity.EntityType))
            {
                errors.Add($"{entity.EntityType.Name} is exposed as '{entity.SetName}' but is not an entity in the model.");
            }

            foreach (var (hookType, filteredType, scope) in entity.FilterScopes)
            {
                if (filteredType != entity.EntityType && filteredType.IsAssignableFrom(entity.EntityType))
                {
                    CheckBaseScope(model, entityTypes, entity.EntityType, hookType, filteredType, scope, errors);
                    continue;
                }

                foreach (var hop in scope.Hops)
                {
                    var navigation = Find(entityTypes.GetValueOrDefault(hop.ParentType), hop.Navigation);
                    if (navigation is null)
                    {
                        errors.Add($"The scope of {hookType.Name} names {hop.ParentType.Name}.{hop.Navigation}, which is not a navigation in the model.");
                    }
                    else if (model.ConfiguredOmissions.OmitsNavigation(hop.ParentType, hop.Navigation, navigation.TargetEntityType.ClrType))
                    {
                        // The scope could never match: no request reaches the place through a navigation the API leaves out.
                        errors.Add($"The scope of {hookType.Name} names {hop.ParentType.Name}.{hop.Navigation}, which ConfigureApi hides.");
                    }
                    else if (!filteredType.IsAssignableFrom(navigation.TargetEntityType.ClrType))
                    {
                        errors.Add($"The scope of {hookType.Name} names {hop.ParentType.Name}.{hop.Navigation}, which leads to {navigation.TargetEntityType.ClrType.Name}, not to {filteredType.Name}.");
                    }
                }
            }
        }

        foreach (var navigation in model.Navigations.OrderBy(n => n.ParentType.Name + "." + n.Name, StringComparer.Ordinal))
        {
            var parent = entityTypes.GetValueOrDefault(navigation.ParentType);
            if (parent is null)
            {
                // Already reported as a missing entity.
                continue;
            }

            var name = $"{navigation.ParentType.Name}.{navigation.Name}";
            var found = Find(parent, navigation.Name);
            if (found is null)
            {
                errors.Add($"{name} is not a navigation in the model.");
            }
            else if (found.TargetEntityType.ClrType != navigation.ChildType)
            {
                errors.Add($"{name} leads to {found.TargetEntityType.ClrType.Name} in the model, not to {navigation.ChildType.Name}.");
            }
            else if (found.IsCollection != navigation.IsCollection)
            {
                errors.Add($"{name} is {(found.IsCollection ? "a collection" : "a reference")} in the model but is registered as {(navigation.IsCollection ? "a collection" : "a reference")}.");
            }
        }

        foreach (var (parentType, name) in model.ConfiguredOmissions.NamedNavigations)
        {
            if (Find(entityTypes.GetValueOrDefault(parentType), name) is null)
            {
                errors.Add($"ConfigureApi hides {parentType.Name}.{name}, which is not a navigation in the model.");
            }
        }

        CheckCascades(model, efModel, errors);

        if (errors.Count > 0)
        {
            throw new ApiModelValidationException(errors);
        }

        if (logger is not null && model.TryClaimStartupLog())
        {
            LogOperationsWithoutAuthorizer(model, logger);
            foreach (var unused in model.UnusedHooks)
            {
                Log.ReferencedHookUnused(logger, unused.Hook, unused.Assembly, unused.Context);
            }
        }
    }

    /// <summary>
    /// Logs every operation that has no authorizer of its own, once each, in name order; a bound operation is named
    /// with the set it is bound to, so that operations of the same name can be told apart.
    /// </summary>
    private static void LogOperationsWithoutAuthorizer(ApiModel model, ILogger logger)
    {
        var unauthorized = model.Operations
            .Where(o => !o.HasAuthorizers)
            .Select(o => (o.Name, Binding: o.BoundType is { } bound ? $" bound to {model.FindEntity(bound)?.SetName ?? bound.Name}" : string.Empty))
            .OrderBy(o => o.Name, StringComparer.Ordinal)
            .ThenBy(o => o.Binding, StringComparer.Ordinal);
        foreach (var (name, binding) in unauthorized)
        {
            Log.OperationWithoutAuthorizer(logger, name, binding);
        }
    }

    /// <summary>
    /// Reports relationships whose delete behaviour makes the database change dependents without running their hooks:
    /// a <see cref="DeleteBehavior.Cascade"/> onto an entity with delete hooks, and a <see cref="DeleteBehavior.SetNull"/>
    /// onto an entity with update hooks. The client behaviours (<see cref="DeleteBehavior.ClientCascade"/>,
    /// <see cref="DeleteBehavior.ClientSetNull"/>) are not reported: they act only on dependents the context tracks,
    /// and a write loads none. A relationship is checked for every entity type that has it, so a type derived from
    /// the dependent is checked with its own hooks. A cascade chain needs no walk: every link of it is a cascading
    /// relationship of its own, whose dependent is checked in turn, and cycles cannot loop because each relationship
    /// is visited once per entity type.
    /// </summary>
    private static void CheckCascades(ApiModel model, IModel efModel, List<string> errors)
    {
        var found = new List<string>();
        foreach (var entityType in efModel.GetEntityTypes())
        {
            // GetForeignKeys includes the keys a derived type inherits; the dependent is the type that has the hooks.
            foreach (var key in entityType.GetForeignKeys())
            {
                var cascades = key.DeleteBehavior is DeleteBehavior.Cascade;
                var nulls = key.DeleteBehavior is DeleteBehavior.SetNull;
                if (!cascades && !nulls)
                {
                    continue;
                }

                var dependent = entityType.ClrType;
                var binding = model.FindEntity(dependent);
                var hookType = cascades ? binding?.FirstDeleteHookType : binding?.FirstUpdateHookType;
                if (hookType is null)
                {
                    continue;
                }

                var principal = key.PrincipalEntityType.ClrType.Name;
                var relationship = key.PrincipalToDependent?.Name
                    ?? key.DependentToPrincipal?.Name
                    ?? string.Join(',', key.Properties.Select(p => p.Name));
                var message = $"Deleting a {principal} {(cascades ? "cascades to" : "sets the foreign key of")} {dependent.Name} "
                    + $"(relationship {principal}.{relationship}) in the database without running the {(cascades ? "delete" : "update")} hooks of {dependent.Name} "
                    + $"({hookType.Name}). Use DeleteBehavior.Restrict or NoAction, or move the hook.";
                found.Add(message);
            }
        }

        errors.AddRange(found.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Checks the scope of a filter written against a base type or interface, as registered on one entity. A hop names
    /// its parent through the base type, so it matches every navigation of that name on a type assignable to the
    /// parent; on this entity it must be one that leads to the entity, or the hop would never match here.
    /// </summary>
    private static void CheckBaseScope(
        ApiModel model,
        Dictionary<Type, IEntityType> entityTypes,
        Type entity,
        Type hookType,
        Type baseType,
        ScopeDefinition scope,
        List<string> errors)
    {
        foreach (var hop in scope.Hops)
        {
            var name = $"{hop.ParentType.Name}.{hop.Navigation}";
            var navigations = entityTypes
                .Where(e => hop.ParentType.IsAssignableFrom(e.Key))
                .Select(e => (Parent: e.Key, Navigation: Find(e.Value, hop.Navigation)))
                .Where(n => n.Navigation is not null)
                .ToList();
            var reaching = navigations.Where(n => entity.IsAssignableFrom(n.Navigation!.TargetEntityType.ClrType)).ToList();
            if (navigations.Count == 0)
            {
                errors.Add($"The scope of {hookType.Name} on {entity.Name} names {name}, which is not a navigation in the model.");
            }
            else if (reaching.Count == 0)
            {
                errors.Add($"The scope of {hookType.Name} names {name}, which does not lead to {entity.Name}; the filter is registered on {entity.Name} through {baseType.Name}, where the hop would never match.");
            }
            else if (reaching.TrueForAll(n => model.ConfiguredOmissions.OmitsNavigation(n.Parent, hop.Navigation, n.Navigation!.TargetEntityType.ClrType)))
            {
                // The scope could never match on this entity: no request reaches it through a navigation the API leaves out.
                errors.Add($"The scope of {hookType.Name} names {name}, which ConfigureApi hides on the way to {entity.Name}.");
            }
        }
    }

    /// <summary>
    /// Finds a navigation by name, including the skip navigations of many-to-many relationships.
    /// </summary>
    private static INavigationBase? Find(IEntityType? entityType, string name)
        => (INavigationBase?)entityType?.FindNavigation(name) ?? entityType?.FindSkipNavigation(name);
}

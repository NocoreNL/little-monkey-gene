using Microsoft.EntityFrameworkCore.Metadata;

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
    public static void Validate(ApiModel model, IModel efModel)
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
                foreach (var hop in scope.Hops)
                {
                    var navigation = Find(entityTypes.GetValueOrDefault(hop.ParentType), hop.Navigation);
                    if (navigation is null)
                    {
                        errors.Add($"The scope of {hookType.Name} names {hop.ParentType.Name}.{hop.Navigation}, which is not a navigation in the model.");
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

        if (errors.Count > 0)
        {
            throw new ApiModelValidationException(errors);
        }
    }

    /// <summary>
    /// Finds a navigation by name, including the skip navigations of many-to-many relationships.
    /// </summary>
    private static INavigationBase? Find(IEntityType? entityType, string name)
        => (INavigationBase?)entityType?.FindNavigation(name) ?? entityType?.FindSkipNavigation(name);
}

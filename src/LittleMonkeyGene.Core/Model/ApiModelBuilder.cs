using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Builds an <see cref="ApiModel"/>. Generated code calls this with closed type arguments; tests and applications
/// without the generator can call it by hand.
/// </summary>
public sealed class ApiModelBuilder
{
    private readonly List<EntityBinding> _entities = [];
    private readonly List<NavigationBinding> _navigations = [];
    private readonly List<CallerContextRegistration> _callerContexts = [];

    /// <summary>
    /// Exposes an entity set and registers the hooks of its entity type.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="setName">The name of the entity set, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the entity.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder Entity<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(
        string setName,
        Action<EntityBuilder<T>> configure)
        where T : class
    {
        ArgumentException.ThrowIfNullOrEmpty(setName);
        ArgumentNullException.ThrowIfNull(configure);
        var binding = new EntityBinding<T>(setName);
        configure(new EntityBuilder<T>(binding));
        _entities.Add(binding);
        return this;
    }

    /// <summary>
    /// Registers a collection navigation between two exposed entity types.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    /// <typeparam name="TChild">The entity type of the related entities.</typeparam>
    /// <param name="name">The name of the navigation, as used in requests.</param>
    /// <param name="navigation">The navigation property.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder Collection<TParent, TChild>(
        string name,
        Expression<Func<TParent, IEnumerable<TChild>>> navigation)
        where TParent : class
        where TChild : class
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(navigation);
        _navigations.Add(new NavigationBinding<TParent, TChild>(name, navigation));
        return this;
    }

    /// <summary>
    /// Registers a reference navigation between two exposed entity types.
    /// </summary>
    /// <typeparam name="TParent">The entity type that declares the navigation.</typeparam>
    /// <typeparam name="TChild">The entity type of the related entity.</typeparam>
    /// <param name="name">The name of the navigation, as used in requests.</param>
    /// <param name="navigation">The navigation property.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder Reference<TParent, TChild>(
        string name,
        Expression<Func<TParent, TChild>> navigation)
        where TParent : class
        where TChild : class
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(navigation);
        _navigations.Add(new NavigationBinding<TParent, TChild>(name, navigation));
        return this;
    }

    /// <summary>
    /// Registers a caller context class, which turns values of <typeparamref name="TValue"/> passed by an in-process
    /// caller into scoped state. The class is resolved from the operation's services as itself. A class that is not
    /// optional must be applied in every operation, through any value type it is registered for.
    /// </summary>
    /// <typeparam name="TValue">The static type of the values the class applies; <see cref="System.Security.Claims.ClaimsPrincipal"/> for the caller itself.</typeparam>
    /// <typeparam name="TClass">The caller context class.</typeparam>
    /// <param name="optional">Whether an operation may run without the class being applied.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder CallerContext<TValue, TClass>(bool optional = false)
        where TValue : notnull
        where TClass : class, ICallerContext<TValue>
    {
        _callerContexts.Add(new CallerContextRegistration(
            typeof(TValue),
            typeof(TClass),
            optional,
            static (services, value, cancellationToken) =>
                services.GetRequiredService<TClass>().Apply((TValue)value, cancellationToken)));
        return this;
    }

    /// <summary>
    /// Produces the model.
    /// </summary>
    /// <returns>The hook table.</returns>
    /// <exception cref="InvalidOperationException">
    /// A set name, entity type or caller context class for a value type is registered twice, or a navigation refers
    /// to an entity that is not registered.
    /// </exception>
    public ApiModel Build()
    {
        var errors = new List<string>();
        errors.AddRange(_entities.GroupBy(e => e.SetName).Where(g => g.Count() > 1)
            .Select(g => $"entity set '{g.Key}' is registered more than once"));
        errors.AddRange(_entities.GroupBy(e => e.EntityType).Where(g => g.Count() > 1)
            .Select(g => $"entity type {g.Key.Name} is registered more than once"));
        var types = _entities.Select(e => e.EntityType).ToHashSet();
        foreach (var navigation in _navigations)
        {
            if (!types.Contains(navigation.ParentType) || !types.Contains(navigation.ChildType))
            {
                errors.Add($"navigation {navigation.ParentType.Name}.{navigation.Name} connects an entity type that is not registered");
            }
        }

        errors.AddRange(_navigations.GroupBy(n => (n.ParentType, n.Name)).Where(g => g.Count() > 1)
            .Select(g => $"navigation {g.Key.ParentType.Name}.{g.Key.Name} is registered more than once"));
        errors.AddRange(_callerContexts.GroupBy(c => (c.ValueType, c.ClassType)).Where(g => g.Count() > 1)
            .Select(g => $"caller context class {g.Key.ClassType.Name} is registered more than once for {g.Key.ValueType.Name}"));
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"The API model is not valid: {string.Join("; ", errors)}.");
        }

        return new ApiModel(_entities, _navigations, _callerContexts);
    }
}

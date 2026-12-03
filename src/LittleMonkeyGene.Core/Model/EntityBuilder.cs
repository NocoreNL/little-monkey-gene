using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the hooks of one entity type. Every hook class is resolved from the request's services as itself.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
public sealed class EntityBuilder<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>
    where T : class
{
    private readonly EntityBinding<T> _binding;

    internal EntityBuilder(EntityBinding<T> binding) => _binding = binding;

    /// <summary>
    /// Registers an authorizer for the entity.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> Authorize<THook>()
        where THook : class, IAuthorize<T>
    {
        _binding.Authorizers.Add(static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a filter that applies everywhere the entity appears.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> Filter<THook>()
        where THook : class, IFilter<T>
        => AddFilter<THook>(ScopeDefinition.Everywhere);

    /// <summary>
    /// Registers a filter that applies where its <see cref="IScoped{T}"/> declaration says.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> ScopedFilter<THook>()
        where THook : class, IFilter<T>, IScoped<T>
        => AddFilter<THook>(ScopeDefinition.For<THook, T>());

    /// <summary>
    /// Registers an asynchronous filter that applies everywhere the entity appears.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AsyncFilter<THook>()
        where THook : class, IAsyncFilter<T>
        => AddAsyncFilter<THook>(ScopeDefinition.Everywhere);

    /// <summary>
    /// Registers an asynchronous filter that applies where its <see cref="IScoped{T}"/> declaration says.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> ScopedAsyncFilter<THook>()
        where THook : class, IAsyncFilter<T>, IScoped<T>
        => AddAsyncFilter<THook>(ScopeDefinition.For<THook, T>());

    /// <summary>
    /// Registers a filter written against a base type or interface of the entity. It applies everywhere the entity appears.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the filter is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseFilter<TBase, THook>()
        where TBase : class
        where THook : class, IFilter<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(TBase),
            ScopeDefinition.Everywhere,
            IsAsync: false,
            static (services, context) =>
                new(BaseFilterAdapter.Adapt<T, TBase>(services.GetRequiredService<THook>().Filter(context)))));
        return this;
    }

    /// <summary>
    /// Registers an asynchronous filter written against a base type or interface of the entity. It applies everywhere the entity appears.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the filter is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAsyncFilter<TBase, THook>()
        where TBase : class
        where THook : class, IAsyncFilter<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(TBase),
            ScopeDefinition.Everywhere,
            IsAsync: true,
            static async (services, context) => BaseFilterAdapter.Adapt<T, TBase>(
                await services.GetRequiredService<THook>().FilterAsync(context).ConfigureAwait(false))));
        return this;
    }

    private static void EnsureAssignableTo<TBase>(Type hookType)
    {
        if (!typeof(TBase).IsAssignableFrom(typeof(T)))
        {
            throw new InvalidOperationException(
                $"{hookType.Name} filters {typeof(TBase).Name}, which {typeof(T).Name} does not derive from or implement.");
        }
    }

    private EntityBuilder<T> AddFilter<THook>(ScopeDefinition scope)
        where THook : class, IFilter<T>
    {
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(T),
            scope,
            IsAsync: false,
            static (services, context) => new(services.GetRequiredService<THook>().Filter(context))));
        return this;
    }

    private EntityBuilder<T> AddAsyncFilter<THook>(ScopeDefinition scope)
        where THook : class, IAsyncFilter<T>
    {
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(T),
            scope,
            IsAsync: true,
            static (services, context) => services.GetRequiredService<THook>().FilterAsync(context)));
        return this;
    }
}

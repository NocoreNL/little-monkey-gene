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

    /// <summary>
    /// Registers a filter written for a derived entity type, so that it follows its rows when they surface through
    /// this base entity. Rows of other types are not affected. It applies everywhere the base entity appears.
    /// </summary>
    /// <typeparam name="TDerived">The derived entity type the filter is written for.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> DerivedFilter<TDerived, THook>()
        where TDerived : class, T
        where THook : class, IFilter<TDerived>
    {
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(TDerived),
            ScopeDefinition.Everywhere,
            IsAsync: false,
            static (services, context) =>
                new(BaseFilterAdapter.AdaptDerived<T, TDerived>(services.GetRequiredService<THook>().Filter(context)))));
        return this;
    }

    /// <summary>
    /// Registers an asynchronous filter written for a derived entity type, so that it follows its rows when they
    /// surface through this base entity. Rows of other types are not affected.
    /// </summary>
    /// <typeparam name="TDerived">The derived entity type the filter is written for.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> DerivedAsyncFilter<TDerived, THook>()
        where TDerived : class, T
        where THook : class, IAsyncFilter<TDerived>
    {
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(TDerived),
            ScopeDefinition.Everywhere,
            IsAsync: true,
            static async (services, context) => BaseFilterAdapter.AdaptDerived<T, TDerived>(
                await services.GetRequiredService<THook>().FilterAsync(context).ConfigureAwait(false))));
        return this;
    }

    /// <summary>
    /// Registers a step that runs before a new entity is validated and saved.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> BeforeInsert<THook>(int order = 0)
        where THook : class, IBeforeInsert<T>
    {
        _binding.BeforeInsert.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a validator that runs after the before-steps.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> Validate<THook>(int order = 0)
        where THook : class, IValidate<T>
    {
        _binding.Validators.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a wrapper around the staging of a new entity; the lowest order is the outermost.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AroundInsert<THook>(int order = 0)
        where THook : class, IAroundInsert<T>
    {
        _binding.AroundInsert.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a step that runs after a new entity is saved, inside the transaction.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AfterInsert<THook>(int order = 0)
        where THook : class, IAfterInsert<T>
    {
        _binding.AfterInsert.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a side effect that runs once the insert has committed.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AfterInsertCommitted<THook>(int order = 0)
        where THook : class, IAfterInsertCommitted<T>
    {
        _binding.AfterInsertCommitted.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a step that runs before an existing entity is saved, inside the transaction.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> BeforeUpdate<THook>(int order = 0)
        where THook : class, IBeforeUpdate<T>
    {
        _binding.BeforeUpdate.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a wrapper around the staging of an update.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AroundUpdate<THook>(int order = 0)
        where THook : class, IAroundUpdate<T>
    {
        _binding.AroundUpdate.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a step that runs after an update is saved, inside the transaction.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AfterUpdate<THook>(int order = 0)
        where THook : class, IAfterUpdate<T>
    {
        _binding.AfterUpdate.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a side effect that runs once the update has committed.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AfterUpdateCommitted<THook>(int order = 0)
        where THook : class, IAfterUpdateCommitted<T>
    {
        _binding.AfterUpdateCommitted.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a step that runs before an existing entity is deleted, inside the transaction.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> BeforeDelete<THook>(int order = 0)
        where THook : class, IBeforeDelete<T>
    {
        _binding.BeforeDelete.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a wrapper around the staging of a delete.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AroundDelete<THook>(int order = 0)
        where THook : class, IAroundDelete<T>
    {
        _binding.AroundDelete.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a step that runs after a delete is saved, inside the transaction.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AfterDelete<THook>(int order = 0)
        where THook : class, IAfterDelete<T>
    {
        _binding.AfterDelete.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
        return this;
    }

    /// <summary>
    /// Registers a side effect that runs once the delete has committed.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    public EntityBuilder<T> AfterDeleteCommitted<THook>(int order = 0)
        where THook : class, IAfterDeleteCommitted<T>
    {
        _binding.AfterDeleteCommitted.Add(order, typeof(THook), static services => services.GetRequiredService<THook>());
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

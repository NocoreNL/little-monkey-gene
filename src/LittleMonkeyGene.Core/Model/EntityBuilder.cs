using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the hooks of one entity type. Every hook class is resolved from the request's services as itself.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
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
        _binding.Authorizers.Add(static services => services.GetRequiredService<THook>().Authorize);
        return this;
    }

    /// <summary>
    /// Registers an authorizer written against a base type or interface of the entity. It joins the entity's own
    /// authorizers in registration order; the first rejection wins.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the authorizer is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAuthorize<TBase, THook>()
        where TBase : class
        where THook : class, IAuthorize<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.Authorizers.Add(static services => services.GetRequiredService<THook>().Authorize);
        return this;
    }

    /// <summary>
    /// Registers the query source of the entity, which starts its top-level reads in place of the set. The filters of
    /// the entity apply on top of it.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity already has a query source.</exception>
    public EntityBuilder<T> Source<THook>()
        where THook : class, IQuerySource<T>
    {
        _binding.SetSource(typeof(THook), static services => services.GetRequiredService<THook>());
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
        return AddBaseFilter<TBase, THook>(ScopeDefinition.Everywhere);
    }

    /// <summary>
    /// Registers a filter written against a base type or interface of the entity that applies where its
    /// <see cref="IScoped{T}"/> declaration says. A navigation the scope lists matches the navigation of the same
    /// name by which this entity is reached; startup validation reports one that does not reach it.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the filter and its scope are written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The entity type is not assignable to <typeparamref name="TBase"/>, or the declared scope is empty, mixed or
    /// names something other than a property.
    /// </exception>
    public EntityBuilder<T> ScopedBaseFilter<TBase, THook>()
        where TBase : class
        where THook : class, IFilter<TBase>, IScoped<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        return AddBaseFilter<TBase, THook>(ScopeDefinition.For<THook, TBase>());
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
        return AddBaseAsyncFilter<TBase, THook>(ScopeDefinition.Everywhere);
    }

    /// <summary>
    /// Registers an asynchronous filter written against a base type or interface of the entity that applies where its
    /// <see cref="IScoped{T}"/> declaration says. A navigation the scope lists matches the navigation of the same
    /// name by which this entity is reached; startup validation reports one that does not reach it.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the filter and its scope are written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The entity type is not assignable to <typeparamref name="TBase"/>, or the declared scope is empty, mixed or
    /// names something other than a property.
    /// </exception>
    public EntityBuilder<T> ScopedBaseAsyncFilter<TBase, THook>()
        where TBase : class
        where THook : class, IAsyncFilter<TBase>, IScoped<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        return AddBaseAsyncFilter<TBase, THook>(ScopeDefinition.For<THook, TBase>());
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
        _binding.InsertHooks.Before.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().BeforeInsert);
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
        _binding.Validators.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().Validate);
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
        _binding.InsertHooks.Around.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AroundInsert);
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
        _binding.InsertHooks.After.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AfterInsert);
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
        _binding.InsertHooks.Committed.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AfterInsertCommitted);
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
        _binding.UpdateHooks.Before.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().BeforeUpdate);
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
        _binding.UpdateHooks.Around.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AroundUpdate);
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
        _binding.UpdateHooks.After.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AfterUpdate);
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
        _binding.UpdateHooks.Committed.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AfterUpdateCommitted);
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
        _binding.DeleteHooks.Before.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().BeforeDelete);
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
        _binding.DeleteHooks.Around.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AroundDelete);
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
        _binding.DeleteHooks.After.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AfterDelete);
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
        _binding.DeleteHooks.Committed.Add(order, typeof(THook), static services => services.GetRequiredService<THook>().AfterDeleteCommitted);
        return this;
    }

    /// <summary>
    /// Registers a step that runs before a new entity is validated and saved, written against a base type or
    /// interface of the entity. It takes its place among the entity's own hooks of the stage by order, then by the
    /// full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseBeforeInsert<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IBeforeInsert<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.InsertHooks.Before.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.BeforeInsert((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a validator that runs after the before-steps, written against a base type or interface of the
    /// entity. It takes its place among the entity's own hooks of the stage by order, then by the full name of
    /// <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseValidate<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IValidate<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.Validators.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.Validate((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a wrapper around the staging of a new entity; the lowest order is the outermost, written against a
    /// base type or interface of the entity. It takes its place among the entity's own hooks of the stage by order,
    /// then by the full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAroundInsert<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAroundInsert<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.InsertHooks.Around.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context, next) => hook.AroundInsert((TBase)(object)item, context.As<TBase>(), next);
        });
        return this;
    }

    /// <summary>
    /// Registers a step that runs after a new entity is saved, inside the transaction, written against a base type
    /// or interface of the entity. It takes its place among the entity's own hooks of the stage by order, then by
    /// the full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAfterInsert<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAfterInsert<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.InsertHooks.After.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.AfterInsert((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a side effect that runs once the insert has committed, written against a base type or interface of
    /// the entity. It takes its place among the entity's own hooks of the stage by order, then by the full name of
    /// <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAfterInsertCommitted<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAfterInsertCommitted<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.InsertHooks.Committed.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.AfterInsertCommitted((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a step that runs before an existing entity is saved, inside the transaction, written against a
    /// base type or interface of the entity. It takes its place among the entity's own hooks of the stage by order,
    /// then by the full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseBeforeUpdate<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IBeforeUpdate<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.UpdateHooks.Before.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.BeforeUpdate((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a wrapper around the staging of an update, written against a base type or interface of the entity.
    /// It takes its place among the entity's own hooks of the stage by order, then by the full name of
    /// <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAroundUpdate<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAroundUpdate<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.UpdateHooks.Around.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context, next) => hook.AroundUpdate((TBase)(object)item, context.As<TBase>(), next);
        });
        return this;
    }

    /// <summary>
    /// Registers a step that runs after an update is saved, inside the transaction, written against a base type or
    /// interface of the entity. It takes its place among the entity's own hooks of the stage by order, then by the
    /// full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAfterUpdate<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAfterUpdate<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.UpdateHooks.After.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.AfterUpdate((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a side effect that runs once the update has committed, written against a base type or interface of
    /// the entity. It takes its place among the entity's own hooks of the stage by order, then by the full name of
    /// <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAfterUpdateCommitted<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAfterUpdateCommitted<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.UpdateHooks.Committed.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.AfterUpdateCommitted((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a step that runs before an existing entity is deleted, inside the transaction, written against a
    /// base type or interface of the entity. It takes its place among the entity's own hooks of the stage by order,
    /// then by the full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseBeforeDelete<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IBeforeDelete<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.DeleteHooks.Before.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.BeforeDelete((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a wrapper around the staging of a delete; one that does not call the next step keeps the entity,
    /// as a soft delete does, written against a base type or interface of the entity. It takes its place among the
    /// entity's own hooks of the stage by order, then by the full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAroundDelete<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAroundDelete<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.DeleteHooks.Around.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context, next) => hook.AroundDelete((TBase)(object)item, context.As<TBase>(), next);
        });
        return this;
    }

    /// <summary>
    /// Registers a step that runs after a delete is saved, inside the transaction, written against a base type or
    /// interface of the entity. It takes its place among the entity's own hooks of the stage by order, then by the
    /// full name of <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAfterDelete<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAfterDelete<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.DeleteHooks.After.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.AfterDelete((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    /// <summary>
    /// Registers a side effect that runs once the delete has committed, written against a base type or interface of
    /// the entity. It takes its place among the entity's own hooks of the stage by order, then by the full name of
    /// <typeparamref name="THook"/>.
    /// </summary>
    /// <typeparam name="TBase">The base type or interface the hook is written against.</typeparam>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <param name="order">The position among hooks of the same stage; lower runs earlier. Generated code passes the value of <see cref="HookOrderAttribute"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The entity type is not assignable to <typeparamref name="TBase"/>.</exception>
    public EntityBuilder<T> BaseAfterDeleteCommitted<TBase, THook>(int order = 0)
        where TBase : class
        where THook : class, IAfterDeleteCommitted<TBase>
    {
        EnsureAssignableTo<TBase>(typeof(THook));
        _binding.DeleteHooks.Committed.Add(order, typeof(THook), static services =>
        {
            var hook = services.GetRequiredService<THook>();
            return (item, context) => hook.AfterDeleteCommitted((TBase)(object)item, context.As<TBase>());
        });
        return this;
    }

    private static void EnsureAssignableTo<TBase>(Type hookType)
    {
        if (!typeof(TBase).IsAssignableFrom(typeof(T)))
        {
            throw new InvalidOperationException(
                $"{hookType.Name} is written for {typeof(TBase).Name}, which {typeof(T).Name} does not derive from or implement.");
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

    private EntityBuilder<T> AddBaseFilter<TBase, THook>(ScopeDefinition scope)
        where TBase : class
        where THook : class, IFilter<TBase>
    {
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(TBase),
            scope,
            IsAsync: false,
            static (services, context) =>
                new(BaseFilterAdapter.Adapt<T, TBase>(services.GetRequiredService<THook>().Filter(context)))));
        return this;
    }

    private EntityBuilder<T> AddBaseAsyncFilter<TBase, THook>(ScopeDefinition scope)
        where TBase : class
        where THook : class, IAsyncFilter<TBase>
    {
        _binding.Filters.Add(new FilterEntry<T>(
            typeof(THook),
            typeof(TBase),
            scope,
            IsAsync: true,
            static async (services, context) => BaseFilterAdapter.Adapt<T, TBase>(
                await services.GetRequiredService<THook>().FilterAsync(context).ConfigureAwait(false))));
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

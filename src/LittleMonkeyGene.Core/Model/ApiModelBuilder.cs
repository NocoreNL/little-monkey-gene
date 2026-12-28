using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Builds an <see cref="ApiModel"/>. Generated code calls this with closed type arguments.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ApiModelBuilder
{
    private readonly List<EntityBinding> _entities = [];
    private readonly List<NavigationBinding> _navigations = [];
    private readonly List<CallerContextRegistration> _callerContexts = [];
    private readonly List<OperationBinding> _operations = [];
    private readonly List<UnusedHook> _unusedHooks = [];

    /// <summary>
    /// Gets the database context the model is built for, as <see cref="For{TContext}"/> records it; <see langword="null"/>
    /// for a builder made with the constructor, which only tests do.
    /// </summary>
    internal Type? ContextType { get; private init; }

    /// <summary>
    /// Gets the API configuration recorded by <see cref="Configure"/>; empty when the context does not configure its API.
    /// </summary>
    internal ApiConfigurationRecord Configuration { get; } = new();

    /// <summary>
    /// Starts the model of <typeparamref name="TContext"/>. The generated <c>BuildModel</c> calls this, so that the model
    /// records the context it was built for and <see cref="ContextModel{TContext}"/> can refuse it for another context.
    /// </summary>
    /// <typeparam name="TContext">The database context the model is built for.</typeparam>
    /// <returns>A new builder that records <typeparamref name="TContext"/>.</returns>
    /// <remarks>
    /// For code the source generator writes; not a supported API, and it can change in any release. The generator
    /// ships with the library, so the code it writes always matches this version.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static ApiModelBuilder For<TContext>()
        where TContext : DbContext
        => new() { ContextType = typeof(TContext) };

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
    /// Exposes the entity sets of descriptor entries, with the navigations the entries list, and no hooks. Generated
    /// code calls this with the context's entries; <see cref="Entity{T}(Action{EntityBuilder{T}})"/> then adds the
    /// hooks of an entity. Duplicates are refused by <see cref="Build"/>, as for sets registered one by one.
    /// </summary>
    /// <param name="sets">The entries of the entity sets.</param>
    /// <returns>This builder.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiModelBuilder Sets(IReadOnlyList<EntitySetEntry> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        var registrar = new SetRegistrar(this);
        foreach (var entry in sets)
        {
            ArgumentNullException.ThrowIfNull(entry);
            entry.Accept(registrar);
        }

        return this;
    }

    /// <summary>
    /// Registers the hooks of an entity type whose set <see cref="Sets"/> already exposed. Generated code calls this
    /// after <see cref="Sets"/>; it may be called more than once for a type, and the hooks add up; their execution order is decided by their order argument and type name, as for any hooks.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="configure">Registers the hooks of the entity.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Sets"/> has not registered a set for <typeparamref name="T"/>.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiModelBuilder Entity<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>(Action<EntityBuilder<T>> configure)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(configure);

        // FirstOrDefault is safe: Build refuses an entity type registered twice, so there is at most one binding.
        var binding = _entities.OfType<EntityBinding<T>>().FirstOrDefault()
            ?? throw new InvalidOperationException($"{typeof(T).Name} has no entity set yet; register the sets before the hooks of their entities.");
        configure(new EntityBuilder<T>(binding));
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
    /// Registers a function.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder Function<TOp, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IFunction<TArgs, TResult>
        => AddOperation(
            name,
            configure,
            OperationKind.Function,
            BindingKind.Unbound,
            null,
            typeof(TArgs),
            typeof(TResult),
            static (op, bound, args, context, ct) => ValueTask.FromResult((object?)op.Invoke((TArgs)args, context)));

    /// <summary>
    /// Registers an asynchronous function.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder AsyncFunction<TOp, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IAsyncFunction<TArgs, TResult>
        => AddOperation(
            name,
            configure,
            OperationKind.Function,
            BindingKind.Unbound,
            null,
            typeof(TArgs),
            typeof(TResult),
            static async (op, bound, args, context, ct) => (object?)await op.InvokeAsync((TArgs)args, context, ct).ConfigureAwait(false));

    /// <summary>
    /// Registers a function bound to one entity.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TEntity">The entity type the operation is bound to.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder BoundFunction<TOp, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IBoundFunction<TEntity, TArgs, TResult>
        where TEntity : class
        => AddOperation(
            name,
            configure,
            OperationKind.Function,
            BindingKind.Entity,
            typeof(TEntity),
            typeof(TArgs),
            typeof(TResult),
            static (op, bound, args, context, ct) => ValueTask.FromResult((object?)op.Invoke((TEntity)bound!, (TArgs)args, context)));

    /// <summary>
    /// Registers an asynchronous function bound to one entity.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TEntity">The entity type the operation is bound to.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder AsyncBoundFunction<TOp, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IAsyncBoundFunction<TEntity, TArgs, TResult>
        where TEntity : class
        => AddOperation(
            name,
            configure,
            OperationKind.Function,
            BindingKind.Entity,
            typeof(TEntity),
            typeof(TArgs),
            typeof(TResult),
            static async (op, bound, args, context, ct) => (object?)await op.InvokeAsync((TEntity)bound!, (TArgs)args, context, ct).ConfigureAwait(false));

    /// <summary>
    /// Registers a function bound to an entity set.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TEntity">The entity type the operation is bound to.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder CollectionFunction<TOp, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, ICollectionFunction<TEntity, TArgs, TResult>
        where TEntity : class
        => AddOperation(
            name,
            configure,
            OperationKind.Function,
            BindingKind.Collection,
            typeof(TEntity),
            typeof(TArgs),
            typeof(TResult),
            static (op, bound, args, context, ct) => ValueTask.FromResult((object?)op.Invoke((IQueryable<TEntity>)bound!, (TArgs)args, context)));

    /// <summary>
    /// Registers an asynchronous function bound to an entity set.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TEntity">The entity type the operation is bound to.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder AsyncCollectionFunction<TOp, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IAsyncCollectionFunction<TEntity, TArgs, TResult>
        where TEntity : class
        => AddOperation(
            name,
            configure,
            OperationKind.Function,
            BindingKind.Collection,
            typeof(TEntity),
            typeof(TArgs),
            typeof(TResult),
            static async (op, bound, args, context, ct) => (object?)await op.InvokeAsync((IQueryable<TEntity>)bound!, (TArgs)args, context, ct).ConfigureAwait(false));

    /// <summary>
    /// Registers an action.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder Action<TOp, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IAction<TArgs, TResult>
        => AddOperation(
            name,
            configure,
            OperationKind.Action,
            BindingKind.Unbound,
            null,
            typeof(TArgs),
            typeof(TResult),
            static async (op, bound, args, context, ct) =>
            {
                var result = await op.InvokeAsync((TArgs)args, (ActionContext)context, ct).ConfigureAwait(false);
                return (object?)new ActionOutcome(result.Problem, result.IsSuccess ? result.Value : null);
            });

    /// <summary>
    /// Registers an action bound to one entity.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TEntity">The entity type the operation is bound to.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder BoundAction<TOp, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, IBoundAction<TEntity, TArgs, TResult>
        where TEntity : class
        => AddOperation(
            name,
            configure,
            OperationKind.Action,
            BindingKind.Entity,
            typeof(TEntity),
            typeof(TArgs),
            typeof(TResult),
            static async (op, bound, args, context, ct) =>
            {
                var result = await op.InvokeAsync((TEntity)bound!, (TArgs)args, (ActionContext)context, ct).ConfigureAwait(false);
                return (object?)new ActionOutcome(result.Problem, result.IsSuccess ? result.Value : null);
            });

    /// <summary>
    /// Registers an action bound to an entity set.
    /// </summary>
    /// <typeparam name="TOp">The operation class, resolved from the request's services as itself.</typeparam>
    /// <typeparam name="TEntity">The entity type the operation is bound to.</typeparam>
    /// <typeparam name="TArgs">The type of the arguments.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <param name="name">The name of the operation, as used in requests.</param>
    /// <param name="configure">Registers the hooks of the operation.</param>
    /// <returns>This builder.</returns>
    public ApiModelBuilder CollectionAction<TOp, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity, TArgs, [DynamicallyAccessedMembers(Trimming.ResultMembers)] TResult>(string name, Action<OperationBuilder<TOp>>? configure = null)
        where TOp : class, ICollectionAction<TEntity, TArgs, TResult>
        where TEntity : class
        => AddOperation(
            name,
            configure,
            OperationKind.Action,
            BindingKind.Collection,
            typeof(TEntity),
            typeof(TArgs),
            typeof(TResult),
            static async (op, bound, args, context, ct) =>
            {
                var result = await op.InvokeAsync((IQueryable<TEntity>)bound!, (TArgs)args, (ActionContext)context, ct).ConfigureAwait(false);
                return (object?)new ActionOutcome(result.Problem, result.IsSuccess ? result.Value : null);
            });

    /// <summary>
    /// Records the API configuration of the context, which <see cref="Build"/> applies. Generated code calls this
    /// with the context's <see cref="IConfigureApi{TContext}.ConfigureApi"/>; the lambdas are read here, once.
    /// </summary>
    /// <param name="apply">Fills the record, typically through an <see cref="ApiConfiguration{TContext}"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">A lambda of the configuration is not a plain property access on its parameter.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiModelBuilder Configure(Action<ApiConfigurationRecord> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        apply(Configuration);
        return this;
    }

    /// <summary>
    /// Records a hook class that a referenced assembly lists but that matches no entity of the context, so that the
    /// startup check logs it. Generated code calls this; the hook itself is not registered.
    /// </summary>
    /// <param name="hook">The full name of the hook class.</param>
    /// <param name="assembly">The name of the assembly that lists it.</param>
    /// <param name="context">The name of the database context.</param>
    /// <returns>This builder.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiModelBuilder UnusedReferencedHook(string hook, string assembly, string context)
    {
        ArgumentNullException.ThrowIfNull(hook);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(context);
        _unusedHooks.Add(new UnusedHook(hook, assembly, context));
        return this;
    }

    /// <summary>
    /// Records a caller context class that a referenced assembly lists but that is limited with
    /// <see cref="IForContext{TContext}"/> to other contexts, so that the startup check logs it. Generated code calls
    /// this; the class itself is not registered.
    /// </summary>
    /// <param name="type">The full name of the caller context class.</param>
    /// <param name="assembly">The name of the assembly that lists it.</param>
    /// <param name="context">The name of the database context.</param>
    /// <returns>This builder.</returns>
    /// <remarks>
    /// For code the source generator writes; not a supported API, and it can change in any release. The generator
    /// ships with the library, so the code it writes always matches this version.
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiModelBuilder UnusedReferencedCallerContext(string type, string assembly, string context)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(context);
        _unusedHooks.Add(new UnusedHook(type, assembly, context, UnusedClassKind.CallerContext));
        return this;
    }

    /// <summary>
    /// Produces the model, with the API configuration applied: hidden entity types are left out with every navigation
    /// to or from them, hidden navigations are left out, hidden properties are recorded, and nested-only entities are
    /// marked.
    /// </summary>
    /// <returns>The hook table.</returns>
    /// <exception cref="InvalidOperationException">
    /// A set name, entity type or caller context class for a value type is registered twice; a navigation refers
    /// to an entity that is not registered; the configuration names a set that is not registered, hides or marks
    /// nested-only part of an inheritance hierarchy, or hides a navigation through a type derived from the top-most type
    /// that registers it; or an operation is bound to a hidden type or returns one. A hidden member that is not a registered
    /// navigation, such as a scalar property or a navigation to a type without a set, is accepted here; the validator
    /// checks it against the EF Core model.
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
        var (hiddenTypes, droppedNavigations, namedMembers) = ApplyConfiguration(errors);
        types.ExceptWith(hiddenTypes);
        errors.AddRange(ValidateOperations(types, hiddenTypes));
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"The API model is not valid: {string.Join("; ", errors)}.");
        }

        return new ApiModel(
            _entities.Where(e => !hiddenTypes.Contains(e.EntityType)),
            _navigations.Where(n => !droppedNavigations.Contains(n)),
            _callerContexts,
            _operations,
            new ConfiguredOmissions(
                hiddenTypes,
                droppedNavigations.Select(n => (n.ParentType, n.Name)).Concat(namedMembers),
                Configuration.HiddenMembers.Distinct().Select(n => (n.ParentType, n.Name))),
            _unusedHooks,
            ContextType);
    }

    private static string Describe(OperationBinding operation)
        => $"operation '{operation.Name}' " + (operation.BoundType is { } bound ? $"bound to {bound.Name}" : "(unbound)");

    private ApiModelBuilder AddOperation<TOp>(
        string name,
        Action<OperationBuilder<TOp>>? configure,
        OperationKind kind,
        BindingKind binding,
        Type? boundType,
        Type argsType,
        [DynamicallyAccessedMembers(Trimming.ResultMembers)] Type resultType,
        Func<TOp, object?, object, FunctionContext, CancellationToken, ValueTask<object?>> invoke)
        where TOp : class
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var operation = new OperationBinding<TOp>(name, kind, binding, boundType, argsType, resultType, invoke);
        configure?.Invoke(new OperationBuilder<TOp>(operation));
        _operations.Add(operation);
        return this;
    }

    /// <summary>
    /// Applies the API configuration to the registrations: marks the nested-only entities, and finds the hidden types
    /// and the navigations dropped with them or by name. Set names that match no registration are errors. A navigation
    /// hidden by name is dropped on the named type and on every type derived from it; it is returned apart as well,
    /// so that the adapters leave it out silently on those types even where it is not registered. A scalar property
    /// hidden by name matches no navigation registration and is only returned apart.
    /// </summary>
    /// <param name="errors">Where errors in the configuration are added.</param>
    /// <returns>
    /// The hidden entity types, the navigation registrations to drop, and the members hidden by name, each by the type
    /// it is named on.
    /// </returns>
    private (HashSet<Type> HiddenTypes, HashSet<NavigationBinding> DroppedNavigations, List<(Type ParentType, string Name)> NamedMembers) ApplyConfiguration(List<string> errors)
    {
        var registered = _entities.Select(e => e.EntityType).ToHashSet();
        foreach (var set in Configuration.HiddenSets.Where(s => !registered.Contains(s.EntityType)).Distinct())
        {
            errors.Add($"ConfigureApi hides the entity set '{set.Name}', which is not registered");
        }

        foreach (var set in Configuration.NestedOnlySets.Where(s => !registered.Contains(s.EntityType)).Distinct())
        {
            errors.Add($"ConfigureApi makes the entity set '{set.Name}' nested-only, which is not registered");
        }

        var hiddenTypes = Configuration.HiddenSets.Select(s => s.EntityType).Where(registered.Contains).ToHashSet();
        var nestedOnlyTypes = Configuration.NestedOnlySets.Select(s => s.EntityType).ToHashSet();
        foreach (var set in Configuration.HiddenSets.Where(s => nestedOnlyTypes.Contains(s.EntityType)).Distinct())
        {
            errors.Add($"ConfigureApi both hides the entity set '{set.Name}' and makes it nested-only");
        }

        foreach (var hidden in hiddenTypes)
        {
            // Rows of the hidden type would still flow through the exposed base or derived set.
            foreach (var exposed in registered.Where(t => t != hidden && !hiddenTypes.Contains(t)
                && (t.IsAssignableFrom(hidden) || hidden.IsAssignableFrom(t))))
            {
                errors.Add($"ConfigureApi hides {hidden.Name}, which shares an inheritance hierarchy with the exposed {exposed.Name}; hide the whole hierarchy or none of it");
            }
        }

        foreach (var nested in nestedOnlyTypes.Where(t => registered.Contains(t) && !hiddenTypes.Contains(t)))
        {
            // Rows of the nested-only type would still be read at the top level through the base or derived set.
            foreach (var topLevel in registered.Where(t => t != nested && !nestedOnlyTypes.Contains(t) && !hiddenTypes.Contains(t)
                && (t.IsAssignableFrom(nested) || nested.IsAssignableFrom(t))))
            {
                errors.Add($"ConfigureApi marks {nested.Name} nested-only, which shares an inheritance hierarchy with the top-level {topLevel.Name}; mark the whole hierarchy or none of it");
            }
        }

        foreach (var entity in _entities)
        {
            entity.NestedOnly = nestedOnlyTypes.Contains(entity.EntityType) && !hiddenTypes.Contains(entity.EntityType);
        }

        var dropped = _navigations.Where(n => hiddenTypes.Contains(n.ParentType) || hiddenTypes.Contains(n.ChildType)).ToHashSet();
        var named = new List<(Type ParentType, string Name)>();
        foreach (var hidden in Configuration.HiddenMembers.Distinct())
        {
            // Hidden only on the top-most type that registers it: hiding it through a derived type would leave it on
            // the base, and so on every sibling and on the base set, or hide it for every sibling.
            if (DeclaringType(hidden.ParentType, hidden.Name) is { } declaring && declaring != hidden.ParentType)
            {
                errors.Add($"ConfigureApi hides {hidden.ParentType.Name}.{hidden.Name}, which is registered on {declaring.Name}; hide it as Hide<{declaring.Name}>");
                continue;
            }

            // Dropped on the type and on every type derived from it: an inherited navigation is registered on each
            // entity type with a set, and a query on a derived type would find the derived registration. One that is
            // not registered at all, for example because its target has no set, is checked by the validator against
            // the EF Core model, and the adapters leave it out without a warning.
            dropped.UnionWith(_navigations.Where(n => n.Name == hidden.Name && hidden.ParentType.IsAssignableFrom(n.ParentType)));
            named.Add((hidden.ParentType, hidden.Name));
        }

        return (hiddenTypes, dropped, named);
    }

    /// <summary>
    /// Finds the top-most type that registers a navigation, among a type and its base types.
    /// </summary>
    /// <param name="parentType">The type the navigation is named on.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <returns>The base-most type with a registration of that name; <see langword="null"/> when none has one.</returns>
    private Type? DeclaringType(Type parentType, string name)
    {
        Type? declaring = null;
        for (var type = parentType; type is not null; type = type.BaseType)
        {
            if (_navigations.Any(n => n.ParentType == type && n.Name == name))
            {
                declaring = type;
            }
        }

        return declaring;
    }

    private List<string> ValidateOperations(HashSet<Type> entityTypes, HashSet<Type> hiddenTypes)
    {
        var errors = new List<string>();

        // A value result must not carry a hidden entity either: nothing filters it.
        var modelTypes = entityTypes.Union(hiddenTypes).ToHashSet();
        foreach (var operation in _operations)
        {
            if (operation.BoundType is { } hiddenBound && hiddenTypes.Contains(hiddenBound))
            {
                errors.Add($"operation '{operation.Name}' is bound to {hiddenBound.Name}, which ConfigureApi hides");
                continue;
            }

            // Classified against the hidden types first, to find a result that carries one of them.
            operation.Classify(hiddenTypes);
            if (operation.ResultEntityType is { } hiddenResult)
            {
                errors.Add($"{Describe(operation)} returns {TypeNames.Of(operation.ResultType)}, and ConfigureApi hides {hiddenResult.Name}");
                continue;
            }

            operation.Classify(entityTypes);
            if (operation.BoundType is { } bound && !entityTypes.Contains(bound))
            {
                errors.Add($"{Describe(operation)} is bound to a type that has no entity set");
            }

            if (operation.Kind == OperationKind.Action && operation.Shape == ResultShape.Query)
            {
                errors.Add($"{Describe(operation)} is an action and cannot return a query");
            }

            if (operation.Shape == ResultShape.Value
                && operation.ResultType.IsGenericType
                && operation.ResultType.GetGenericTypeDefinition() == typeof(IQueryable<>))
            {
                // Only a query over an exposed entity type is filtered, authorized and composed.
                errors.Add($"{Describe(operation)} returns {TypeNames.Of(operation.ResultType)}; a query result must be over an exposed entity type");
            }
            else if (operation.Shape == ResultShape.Value && EntityCarriage.Check(operation, modelTypes) is { } refusal)
            {
                // The list of errors ends with one period of its own.
                errors.Add(refusal.TrimEnd('.'));
            }

            if (operation.Kind == OperationKind.Function && operation.Shape == ResultShape.None)
            {
                errors.Add($"{Describe(operation)} is a function and cannot return NoResult");
            }
        }

        errors.AddRange(_operations.GroupBy(o => (o.Name, o.BoundType)).Where(g => g.Count() > 1)
            .Select(g => $"{Describe(g.First())} is registered more than once"));
        return errors;
    }
}

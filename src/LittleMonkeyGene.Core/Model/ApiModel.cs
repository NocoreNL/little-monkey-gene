using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// The hook table: which entities are exposed, how they are related, and which hooks run for each of them.
/// Generated code fills it through <see cref="ApiModelBuilder"/>.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ApiModel
{
    private readonly Dictionary<string, EntityBinding> _bySet;
    private readonly Dictionary<Type, EntityBinding> _byType;
    private readonly Dictionary<EntityBinding, EntityBinding[]> _readAuthorized;
    private readonly Dictionary<(Type Parent, string Name), NavigationBinding> _navigations;
    private readonly Dictionary<Type, CallerContextRegistration[]> _callerContexts;
    private readonly Dictionary<(string Name, Type? BoundType), OperationBinding> _operations;
    private int _startupLogged;
    private HiddenMemberCheck? _hiddenMemberCheck;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApiModel"/> class. <see cref="ApiModelBuilder.Build"/> calls this.
    /// </summary>
    /// <param name="entities">The exposed entities with their hooks.</param>
    /// <param name="navigations">The navigations between the exposed entities.</param>
    /// <param name="callerContexts">The caller context classes, per value type.</param>
    /// <param name="operations">The operations; none when <see langword="null"/>.</param>
    /// <param name="configuredOmissions">What the API configuration left out; nothing when <see langword="null"/>.</param>
    /// <param name="unusedHooks">The listed classes the context does not use; none when <see langword="null"/>.</param>
    /// <param name="contextType">The database context the model was built for; <see langword="null"/> for none.</param>
    internal ApiModel(
        IEnumerable<EntityBinding> entities,
        IEnumerable<NavigationBinding> navigations,
        IEnumerable<CallerContextRegistration> callerContexts,
        IEnumerable<OperationBinding>? operations = null,
        ConfiguredOmissions? configuredOmissions = null,
        IEnumerable<UnusedHook>? unusedHooks = null,
        Type? contextType = null)
    {
        ContextType = contextType;
        ConfiguredOmissions = configuredOmissions ?? ConfiguredOmissions.None;
        HiddenValues = new HiddenValues(ConfiguredOmissions);
        UnusedHooks = [.. unusedHooks ?? []];
        _bySet = entities.ToDictionary(e => e.SetName, StringComparer.Ordinal);
        _byType = _bySet.Values.ToDictionary(e => e.EntityType);
        foreach (var entity in _bySet.Values)
        {
            entity.Model = this;
        }

        // A read of a type returns the rows of its derived types too, so it is authorized for each of them that has a
        // registration, and thus authorizers, of its own.
        _readAuthorized = _bySet.Values.ToDictionary(
            e => e,
            e => (EntityBinding[])[e, .. _bySet.Values.Where(d => d.EntityType.IsSubclassOf(e.EntityType))]);

        _navigations = navigations.ToDictionary(n => (n.ParentType, n.Name));
        Operations = [.. operations ?? []];
        _operations = Operations.ToDictionary(o => (o.Name, o.BoundType));

        // Per value type, the classes run in order of full type name, so the order does not depend on registration.
        CallerContexts = [.. callerContexts];
        _callerContexts = CallerContexts.GroupBy(c => c.ValueType).ToDictionary(
            g => g.Key,
            g => g.OrderBy(c => c.ClassType.FullName ?? c.ClassType.Name, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Gets the database context the model was built for, as the generated <c>BuildModel</c> records it; <see langword="null"/>
    /// for a model built without one, which only tests do.
    /// </summary>
    internal Type? ContextType { get; }

    internal IReadOnlyCollection<EntityBinding> Entities => _bySet.Values;

    internal IReadOnlyCollection<NavigationBinding> Navigations => _navigations.Values;

    /// <summary>
    /// Gets what the API configuration left out of the model, so that adapters can leave it out without a warning.
    /// </summary>
    internal ConfiguredOmissions ConfiguredOmissions { get; }

    /// <summary>
    /// Gets the reset of the hidden properties of an entity that leaves the pipeline for a caller.
    /// </summary>
    internal HiddenValues HiddenValues { get; }

    /// <summary>
    /// Gets every caller context registration, in registration order.
    /// </summary>
    internal IReadOnlyList<CallerContextRegistration> CallerContexts { get; }

    /// <summary>
    /// Gets every operation, in registration order.
    /// </summary>
    internal IReadOnlyList<OperationBinding> Operations { get; }

    /// <summary>
    /// Gets the classes that referenced assemblies list but that the context does not use, in registration order: hook
    /// classes that match no entity of the context or are limited to other contexts, and caller context classes limited
    /// to other contexts. The startup check logs them.
    /// </summary>
    internal IReadOnlyList<UnusedHook> UnusedHooks { get; }

    /// <summary>
    /// Claims the right to write the startup log of the model, the operations without an authorizer and the unused
    /// referenced classes: <see langword="true"/> for the first caller only, so that a host serving several adapters from
    /// this shared model logs each entry once.
    /// </summary>
    /// <returns><see langword="true"/> when this call is the first.</returns>
    internal bool TryClaimStartupLog() => Interlocked.Exchange(ref _startupLogged, 1) == 0;

    internal EntityBinding? FindEntity(string setName) => _bySet.GetValueOrDefault(setName);

    internal EntityBinding? FindEntity(Type entityType) => _byType.GetValueOrDefault(entityType);

    /// <summary>
    /// Gets the entity types whose read authorizers a read of an entity type runs: the type itself first, then every
    /// registered entity type derived from it, in registration order. A read through a base set, or through a
    /// navigation typed as the base, returns the rows of the derived types, so it must pass their authorizers too.
    /// </summary>
    /// <param name="binding">The binding of the type that is read; it belongs to this model.</param>
    /// <returns>The binding, then the bindings of its registered derived types.</returns>
    internal IReadOnlyList<EntityBinding> ReadAuthorized(EntityBinding binding) => _readAuthorized[binding];

    /// <summary>
    /// Finds the binding of an entity type, typed.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <returns>The binding, or <see langword="null"/> when the type is not registered.</returns>
    internal EntityBinding<T>? FindEntity<[DynamicallyAccessedMembers(Trimming.EntityMembers)] T>()
        where T : class
        => FindEntity(typeof(T)) as EntityBinding<T>;

    /// <summary>
    /// Tells whether an entity type is reachable only through navigations: in-process callers, like the external
    /// surfaces, cannot query or write it at the top level, though the code of an operation can.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <returns><see langword="true"/> when the type is registered as nested-only; otherwise <see langword="false"/>.</returns>
    internal bool IsNestedOnly(Type entityType) => FindEntity(entityType)?.NestedOnly == true;

    /// <summary>
    /// Tells whether the API configuration hides a scalar property of an entity type: hidden on the type itself or on
    /// one of its base types. No caller of the API, in-process callers included, may read, filter, order, select or
    /// write such a property, though hooks and the database context may.
    /// </summary>
    /// <param name="entityType">The entity type the property is read on.</param>
    /// <param name="name">The name of a scalar property of the EF Core model.</param>
    /// <returns><see langword="true"/> when the property is hidden; otherwise <see langword="false"/>.</returns>
    internal bool IsHiddenProperty(Type entityType, string name) => ConfiguredOmissions.HidesProperty(entityType, name);

    /// <summary>
    /// Refuses to serve an in-process call when the configuration hides a member the EF Core model cannot do without:
    /// a key, a foreign key or a concurrency token, among the other faults the startup validation reports for hidden
    /// members. A host that uses only the in-process API need not call the validation, so the check runs here, on
    /// first use, and later calls with the same EF Core model repeat the outcome. The cache holds the outcome for the
    /// last EF Core model only: a call with another model checks again and replaces it, which a host that serves one
    /// context type from one model never does.
    /// </summary>
    /// <param name="efModel">The model of the database context of the call.</param>
    /// <exception cref="InvalidOperationException">The configuration hides a member it cannot hide; the message lists every fault.</exception>
    internal void ThrowIfHiddenMembersInvalid(IModel efModel)
    {
        var check = _hiddenMemberCheck;
        if (check is null || !ReferenceEquals(check.EfModel, efModel))
        {
            // Two first calls may both check; they find the same faults, so either result may stay.
            check = new HiddenMemberCheck(efModel, ApiModelValidator.HiddenMemberErrors(this, efModel));
            _hiddenMemberCheck = check;
        }

        if (check.Errors.Count > 0)
        {
            throw new InvalidOperationException(ApiModelValidationException.BuildMessage(check.Errors));
        }
    }

    /// <summary>
    /// Gets the caller context classes registered for a value type, in the order they run.
    /// </summary>
    /// <param name="valueType">The static type of a value passed by the caller.</param>
    /// <returns>The registrations, ordered by full type name of the class; empty when there are none.</returns>
    internal IReadOnlyList<CallerContextRegistration> FindCallerContexts(Type valueType)
        => _callerContexts.GetValueOrDefault(valueType) ?? [];

    /// <summary>
    /// Finds an operation by its name and what it is bound to.
    /// </summary>
    /// <param name="name">The name of the operation.</param>
    /// <param name="boundType">The entity type the operation is bound to, or <see langword="null"/> for an unbound one.</param>
    /// <returns>The operation; <see langword="null"/> when there is none with that name and binding.</returns>
    internal OperationBinding? FindOperation(string name, Type? boundType)
        => _operations.GetValueOrDefault((name, boundType));

    internal NavigationBinding? FindNavigation(Type parentType, string name)
        => _navigations.GetValueOrDefault((parentType, name));

    /// <summary>
    /// Tells whether the API can follow a navigation: it is registered on the parent type or one of its base types
    /// (where a query looks it up), with the same target type and the same kind.
    /// </summary>
    /// <param name="parentType">The entity type the navigation is declared on.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <param name="targetType">The entity type the navigation leads to.</param>
    /// <param name="isCollection">Whether the navigation is a collection.</param>
    /// <returns><see langword="true"/> when a registration matches; otherwise <see langword="false"/>.</returns>
    internal bool CanNavigate(Type parentType, string name, Type targetType, bool isCollection)
    {
        for (var type = parentType; type is not null; type = type.BaseType)
        {
            if (FindNavigation(type, name) is { } binding)
            {
                return binding.ChildType == targetType && binding.IsCollection == isCollection;
            }
        }

        return false;
    }

    /// <summary>
    /// Refuses an item to be written as <paramref name="declared"/> when its runtime type, or a type between the two,
    /// has an entity registration of its own: the write would run only the hooks of <paramref name="declared"/>.
    /// The hooks of a type are chosen by its static type, and the runtime type cannot be turned into one without
    /// generic instantiation at run time, so the caller must write the item as its own type.
    /// </summary>
    /// <param name="declared">The entity type the item is written as.</param>
    /// <param name="item">The item.</param>
    /// <param name="operation">The write, as a verb in the message, such as <c>insert</c>.</param>
    /// <exception cref="ArgumentException">A more derived type of the item has an entity registration.</exception>
    internal void RequireOwnType(Type declared, object item, string operation)
    {
        if (!declared.IsInstanceOfType(item))
        {
            // Not a declared item at all; the write reports that as a problem of its own.
            return;
        }

        for (var type = item.GetType(); type is not null && type != declared; type = type.BaseType)
        {
            if (_byType.ContainsKey(type))
            {
                throw new ArgumentException(
                    $"The item is a {item.GetType().Name}, and {type.Name} has an entity registration and hooks of its own; "
                    + $"{operation} it as {type.Name}, not as {declared.Name}.",
                    nameof(item));
            }
        }
    }

    /// <summary>
    /// The outcome of the hidden-member check for one EF Core model.
    /// </summary>
    /// <param name="EfModel">The EF Core model that was checked.</param>
    /// <param name="Errors">The faults found; empty when there are none.</param>
    private sealed record HiddenMemberCheck(IModel EfModel, IReadOnlyList<string> Errors);
}

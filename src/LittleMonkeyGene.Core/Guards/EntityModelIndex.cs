using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// How a member of an entity type is mapped in the Entity Framework Core model.
/// </summary>
internal enum MemberKind
{
    /// <summary>A mapped scalar property.</summary>
    Property,

    /// <summary>A navigation to a regular entity, including a skip navigation.</summary>
    Navigation,

    /// <summary>A reference navigation from an owner to an entity type it owns (<c>OwnsOne</c>).</summary>
    OwnedReference,

    /// <summary>A collection navigation from an owner to an entity type it owns (<c>OwnsMany</c>).</summary>
    OwnedCollection,

    /// <summary>Anything else: not mapped, a service property, a complex property, a shadow mismatch.</summary>
    Unmapped,
}

/// <summary>
/// What the Entity Framework Core model says about CLR types and members: which types are entities, which members
/// are navigations or mapped properties, and which properties form a primary key. One index is kept per model.
/// </summary>
internal sealed class EntityModelIndex
{
    private static readonly ConditionalWeakTable<IModel, EntityModelIndex> Cache = [];

    private readonly Dictionary<Type, IEntityType> _entityTypes = [];
    private readonly ConcurrentDictionary<Type, bool> _isEntity = new();

    private EntityModelIndex(IModel model)
    {
        // IModel.FindEntityType(Type) demands trimming annotations on the type; matching CLR types of the model's
        // own entity types needs none.
        foreach (var entityType in model.GetEntityTypes())
        {
            _entityTypes.TryAdd(entityType.ClrType, entityType);
        }
    }

    /// <summary>
    /// Gets the index of a model, building it on first use.
    /// </summary>
    /// <param name="model">The model of a database context.</param>
    /// <returns>The index; the same instance for the same model.</returns>
    internal static EntityModelIndex For(IModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Cache.GetValue(model, static m => new EntityModelIndex(m));
    }

    /// <summary>
    /// Decides whether values of a type are entities: the type, or one of its base classes, is an entity type of the model.
    /// </summary>
    /// <param name="type">The CLR type.</param>
    /// <returns><see langword="true"/> for an entity.</returns>
    internal bool IsEntity(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _isEntity.GetOrAdd(type, IsOrDerivesFromEntity, _entityTypes);

        static bool IsOrDerivesFromEntity(Type type, Dictionary<Type, IEntityType> entityTypes)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (entityTypes.ContainsKey(current))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Decides whether a type is a sequence of entities: an array of entities, or an enumerable type (or base
    /// class of one) whose only type argument is an entity.
    /// </summary>
    /// <param name="type">The CLR type.</param>
    /// <param name="element">The entity type of the elements, when it is a sequence of entities.</param>
    /// <returns><see langword="true"/> for a sequence of entities.</returns>
    internal bool IsEntitySequence(Type type, out Type? element)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (type.IsArray)
        {
            element = type.GetElementType();
            return element is not null && IsEntity(element);
        }

        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && current.GenericTypeArguments is [var argument] && IsEntity(argument))
                {
                    element = argument;
                    return true;
                }
            }
        }

        element = null;
        return false;
    }

    /// <summary>
    /// Classifies a member read on an entity type against the model.
    /// </summary>
    /// <param name="entityType">The entity type the member is read on.</param>
    /// <param name="member">The CLR member.</param>
    /// <returns>How the member is mapped; <see cref="MemberKind.Unmapped"/> when the type is not an entity.</returns>
    internal MemberKind Classify(Type entityType, MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(member);
        var model = Find(entityType);
        if (model is null)
        {
            return MemberKind.Unmapped;
        }

        var navigation = (IPropertyBase?)model.FindNavigation(member.Name) ?? model.FindSkipNavigation(member.Name);
        if (navigation is not null)
        {
            return !IsSame(navigation, member)
                ? MemberKind.Unmapped
                : navigation is INavigation { IsOnDependent: false, ForeignKey.IsOwnership: true } owned
                    ? owned.IsCollection ? MemberKind.OwnedCollection : MemberKind.OwnedReference
                    : MemberKind.Navigation;
        }

        var property = model.FindProperty(member.Name);
        return property is not null && IsSame(property, member) ? MemberKind.Property : MemberKind.Unmapped;
    }

    /// <summary>
    /// Decides whether a type is an owned entity type of the model, which is stored as part of its owner.
    /// </summary>
    /// <param name="entityType">The CLR type.</param>
    /// <returns><see langword="true"/> for an owned entity type.</returns>
    internal bool IsOwned(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Find(entityType)?.IsOwned() ?? false;
    }

    /// <summary>
    /// Decides whether a member read on an entity type is a mapped scalar property that the model does not allow to
    /// be null, so that its column holds a value in every row of the type.
    /// </summary>
    /// <param name="entityType">The entity type the member is read on.</param>
    /// <param name="member">The CLR member.</param>
    /// <returns><see langword="true"/> for a mapped property that is not nullable in the model.</returns>
    internal bool IsRequiredProperty(Type entityType, MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(member);
        return Find(entityType)?.FindProperty(member.Name) is { IsNullable: false } property && IsSame(property, member);
    }

    /// <summary>
    /// Decides whether a member read on an entity type is a reference navigation that is never missing: one from the
    /// dependent to its principal over a required foreign key. A navigation from a principal to a dependent, owned
    /// ones included, can always be missing.
    /// </summary>
    /// <param name="entityType">The entity type the member is read on.</param>
    /// <param name="member">The CLR member.</param>
    /// <returns><see langword="true"/> for a reference navigation that every row of the type has.</returns>
    internal bool IsRequiredReference(Type entityType, MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(member);
        return Find(entityType)?.FindNavigation(member.Name) is { IsCollection: false, IsOnDependent: true, ForeignKey.IsRequired: true } navigation
            && IsSame(navigation, member);
    }

    /// <summary>
    /// Decides whether an entity type has a primary key.
    /// </summary>
    /// <param name="entityType">The CLR type.</param>
    /// <returns><see langword="true"/> when the type is an entity with a primary key.</returns>
    internal bool HasPrimaryKey(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Find(entityType)?.FindPrimaryKey() is not null;
    }

    /// <summary>
    /// Finds the model's entity type for a CLR type, or for its nearest base class that is one, without the trimming
    /// annotations <see cref="IModel.FindEntityType(Type)"/> demands.
    /// </summary>
    /// <param name="type">The CLR type.</param>
    /// <returns>The entity type, or <see langword="null"/> when neither the type nor a base class is one.</returns>
    internal IEntityType? FindEntityType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Find(type);
    }

    /// <summary>
    /// Gets the names of the primary key properties of an entity type.
    /// </summary>
    /// <param name="entityType">The entity type.</param>
    /// <returns>The key property names, in key order.</returns>
    /// <exception cref="InvalidOperationException">The type is not an entity, or it has no primary key.</exception>
    internal IReadOnlyList<string> KeyNames(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var model = Find(entityType)
            ?? throw new InvalidOperationException($"{entityType.Name} is not an entity type of the model.");
        var key = model.FindPrimaryKey()
            ?? throw new InvalidOperationException($"{entityType.Name} has no primary key.");
        return key.Properties.Select(p => p.Name).ToArray();
    }

    /// <summary>
    /// Decides whether a mapped property or navigation is backed by the CLR member that was read. A shadow
    /// property, or a mapping to another member of the same name, does not count.
    /// </summary>
    private static bool IsSame(IPropertyBase mapped, MemberInfo member)
    {
        var backing = (MemberInfo?)mapped.PropertyInfo ?? mapped.FieldInfo;
        return backing is not null
            && backing.Name == member.Name
            && backing.DeclaringType == member.DeclaringType;
    }

    /// <summary>
    /// Finds the model's entity type for a CLR type, or for its nearest base class that is one.
    /// </summary>
    private IEntityType? Find(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (_entityTypes.TryGetValue(current, out var entityType))
            {
                return entityType;
            }
        }

        return null;
    }
}

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Resets the properties the API configuration hides on an entity that leaves the pipeline for a caller, in place, so
/// that the object keeps its identity, its runtime type and the concurrency token attached to it. Each hidden property
/// is set through the Entity Framework Core model, as a write sets a property, to its sentinel: the CLR default unless
/// the model configures another. The lists of hidden properties are cached per entity type.
/// </summary>
/// <param name="omissions">What the API configuration left out of the model, hidden properties included.</param>
internal sealed class HiddenValues(ConfiguredOmissions omissions)
{
    private readonly ConcurrentDictionary<(IEntityType Declared, Type Runtime), IProperty[]> _byRuntimeType = new();
    private readonly ConcurrentDictionary<IEntityType, bool> _inHierarchy = new();

    /// <summary>
    /// Tells whether an entity of a type, or of a type derived from it, may carry a hidden property, so that a read of
    /// many rows of a type that carries none leaves them alone without looking at each.
    /// </summary>
    /// <param name="type">The declared entity type of the rows.</param>
    /// <returns><see langword="true"/> when some type of the hierarchy below it has a hidden property.</returns>
    internal bool MayHide(IEntityType type)
        => omissions.NamedMembers.Count > 0
            && _inHierarchy.GetOrAdd(
                type,
                static (declared, self) => declared.GetDerivedTypesInclusive().Any(t => self.Find(t).Length > 0),
                this);

    /// <summary>
    /// Sets every hidden property of an entity to its sentinel, the CLR default unless the model configures another.
    /// The entity's runtime type decides which properties are hidden, so a derived row keeps its type and its own
    /// hidden properties are reset too. An entity without hidden properties is left alone.
    /// </summary>
    /// <param name="db">The database context of the operation, whose entry for the entity sets the values.</param>
    /// <param name="entity">The entity, tracked or not.</param>
    /// <param name="type">The entity type of the rows the entity was read as, or one of its base types.</param>
    internal void Reset(DbContext db, object entity, IEntityType type) => _ = ResetEntry(db, entity, type);

    /// <summary>
    /// Resets the hidden properties of an entity a write hands back to its caller, as <see cref="Reset"/> does, and
    /// then stops tracking it, with the owned values it holds, so that no later save of the context, by a write or by
    /// the host, stores the defaults. The context's own reads then load the entity anew, with its real values. An
    /// entity without hidden properties is left alone, tracked as it was.
    /// </summary>
    /// <param name="db">The database context of the write.</param>
    /// <param name="entity">The written entity, tracked or not.</param>
    /// <param name="type">The entity type of the set the write went through, or one of its base types.</param>
    internal void Release(DbContext db, object entity, IEntityType type)
    {
        // Detaching an owner detaches the owned values it holds as well.
        if (ResetEntry(db, entity, type) is { State: not EntityState.Detached } entry)
        {
            entry.State = EntityState.Detached;
        }
    }

    // The mapped type of an entity's CLR type in the hierarchy of its declared type; a CLR type the model does not map,
    // such as a proxy, is mapped as its nearest mapped base class.
    private static IEntityType RuntimeType(IEntityType declared, Type runtime)
    {
        for (var clrType = runtime; clrType is not null; clrType = clrType.BaseType)
        {
            foreach (var candidate in declared.GetDerivedTypesInclusive())
            {
                if (candidate.ClrType == clrType)
                {
                    return candidate;
                }
            }
        }

        return declared;
    }

    // Resets the entity's hidden properties and gives the entry that set them, or null when it has none.
    private EntityEntry? ResetEntry(DbContext db, object entity, IEntityType type)
    {
        if (omissions.NamedMembers.Count == 0)
        {
            return null;
        }

        var properties = _byRuntimeType.GetOrAdd(
            (type, entity.GetType()),
            static (key, self) => self.Find(RuntimeType(key.Declared, key.Runtime)),
            this);
        if (properties.Length == 0)
        {
            return null;
        }

        // An untracked entity gets a detached entry, which writes through the model's setters without tracking it.
        var entry = db.Entry(entity);
        foreach (var property in properties)
        {
            entry.Property(property).CurrentValue = property.Sentinel;
        }

        return entry;
    }

    // The hidden scalar properties of a type, those it inherits included.
    private IProperty[] Find(IEntityType type)
        => [.. type.GetProperties().Where(p => !p.IsShadowProperty() && omissions.HidesProperty(type.ClrType, p.Name))];
}

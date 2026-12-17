using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace LittleMonkeyGene;

/// <summary>
/// What a context tracked at one moment, with the current values of each entry, so that a failed attempt of a write
/// or an action can put the change tracker back. The snapshot is taken when every entry is
/// <see cref="EntityState.Unchanged"/>: <see cref="Restore"/> gives each entry that state again.
/// </summary>
internal sealed class TrackerSnapshot
{
    private readonly DbContext _db;
    private readonly List<(EntityEntry Entry, PropertyValues Values)> _tracked;

    private TrackerSnapshot(DbContext db, List<(EntityEntry Entry, PropertyValues Values)> tracked)
    {
        _db = db;
        _tracked = tracked;
    }

    /// <summary>
    /// Takes what the context tracks, with the current values of each entry, for <see cref="Restore"/>.
    /// </summary>
    /// <param name="db">The database context of the operation.</param>
    /// <returns>The tracked entries with their values now.</returns>
    internal static TrackerSnapshot Take(DbContext db)
        => new(db, db.ChangeTracker.Entries().Select(e => (Entry: e, Values: e.CurrentValues.Clone())).ToList());

    /// <summary>
    /// Undoes what a failed attempt did to the change tracker: entities it began tracking are detached, and those
    /// tracked when the snapshot was taken get back their values and the unchanged state, even if a hook saved
    /// changes to them in the rolled-back transaction.
    /// </summary>
    internal void Restore()
    {
        var before = _tracked.Select(t => t.Entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var entry in _db.ChangeTracker.Entries().ToList())
        {
            if (!before.Contains(entry.Entity))
            {
                entry.State = EntityState.Detached;
            }
        }

        foreach (var (entry, values) in _tracked)
        {
            entry.CurrentValues.SetValues(values);
            entry.OriginalValues.SetValues(values);
            entry.State = EntityState.Unchanged;
        }
    }
}

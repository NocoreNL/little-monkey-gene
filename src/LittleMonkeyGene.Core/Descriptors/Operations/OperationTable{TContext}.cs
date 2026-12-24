using System.ComponentModel;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The neutral descriptor table of the operations of one context: per operation its parameters and a typed factory
/// for its arguments. The source generator emits it; the adapters read it. Generic in the context so that the tables
/// of two contexts do not collide.
/// </summary>
/// <typeparam name="TContext">The database context.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OperationTable<TContext>
    where TContext : DbContext
{
    private readonly Lazy<IReadOnlyList<OperationEntry>> _entries;

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationTable{TContext}"/> class.
    /// </summary>
    /// <param name="entries">Builds the entries; called once, on first use.</param>
    public OperationTable(Func<IReadOnlyList<OperationEntry>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = new Lazy<IReadOnlyList<OperationEntry>>(entries, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Gets the operations, built on first read.
    /// </summary>
    internal IReadOnlyList<OperationEntry> Entries => _entries.Value;
}

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace LittleMonkeyGene;

/// <summary>
/// A reference navigation in the neutral descriptor table.
/// </summary>
/// <typeparam name="TParent">The parent entity type.</typeparam>
/// <typeparam name="TChild">The referenced entity type.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ReferenceEntry<TParent, [DynamicallyAccessedMembers(Trimming.EntityMembers)] TChild> : NavigationEntry<TParent>
    where TChild : class
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ReferenceEntry{TParent, TChild}"/> class.
    /// </summary>
    /// <param name="name">The navigation name.</param>
    /// <param name="template">An expression reading the reference, for queries.</param>
    /// <param name="get">The compiled reader.</param>
    public ReferenceEntry(string name, Expression<Func<TParent, TChild?>> template, Func<TParent, TChild?> get)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(get);
        Template = template;
        Get = get;
    }

    /// <summary>
    /// Gets the expression reading the reference, for queries.
    /// </summary>
    public Expression<Func<TParent, TChild?>> Template { get; }

    /// <summary>
    /// Gets the compiled reader.
    /// </summary>
    public Func<TParent, TChild?> Get { get; }

    /// <inheritdoc/>
    internal override TResult Accept<TResult>(INavigationEntryVisitor<TParent, TResult> visitor) =>
        visitor.VisitReference(this);
}

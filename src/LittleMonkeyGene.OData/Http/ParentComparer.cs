using System.Runtime.CompilerServices;

namespace LittleMonkeyGene;

/// <summary>
/// Compares the keys of <see cref="ExpandPages"/>: parents by reference, whatever equality their type defines, and
/// branches by reference.
/// </summary>
internal sealed class ParentComparer : IEqualityComparer<(object Parent, ExpandBranch Branch)>
{
    /// <summary>
    /// The one instance.
    /// </summary>
    internal static readonly ParentComparer Instance = new();

    private ParentComparer()
    {
    }

    /// <inheritdoc/>
    public bool Equals((object Parent, ExpandBranch Branch) x, (object Parent, ExpandBranch Branch) y)
        => ReferenceEquals(x.Parent, y.Parent) && ReferenceEquals(x.Branch, y.Branch);

    /// <inheritdoc/>
    public int GetHashCode((object Parent, ExpandBranch Branch) obj)
        => HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Parent), RuntimeHelpers.GetHashCode(obj.Branch));
}

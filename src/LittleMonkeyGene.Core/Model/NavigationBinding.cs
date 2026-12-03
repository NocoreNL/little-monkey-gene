namespace LittleMonkeyGene;

/// <summary>
/// The non-generic face of a navigation between two entity types.
/// </summary>
internal abstract class NavigationBinding
{
    internal abstract string Name { get; }

    internal abstract Type ParentType { get; }

    internal abstract Type ChildType { get; }

    internal abstract bool IsCollection { get; }

    internal abstract IQueryable Navigate(IQueryable parents);
}

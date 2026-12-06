using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

// The records of one tree, which are built and read together.
#pragma warning disable SA1402 // File may only contain a single type

namespace LittleMonkeyGene;

/// <summary>
/// A translated <c>$select</c> and <c>$expand</c>: the selection Core projects, and what the writer writes of it.
/// </summary>
/// <param name="Selection">The selection of the top-level entity type, for <see cref="ApiQuery{T}.Project"/>.</param>
/// <param name="Root">What the writer writes of the top-level entities.</param>
internal sealed record ExpandTree(EntitySelection Selection, ExpandLevel Root);

/// <summary>
/// A property the writer writes, read from an entity seen without its type.
/// </summary>
/// <param name="Name">The property's name.</param>
/// <param name="Get">Reads the property's value from an entity of the level's type.</param>
internal sealed record WritableProperty(string Name, Func<object, object?> Get);

/// <summary>
/// What the writer writes of the entities at one level of an expansion: their properties, their expanded navigations,
/// and whether each carries an ETag.
/// </summary>
/// <param name="Set">The descriptor of the level's entity type.</param>
/// <param name="EdmSet">The EDM set the level's entities belong to.</param>
/// <param name="Properties">The properties to write: the selected ones and the key.</param>
/// <param name="Branches">The expanded navigations, in the order the request gave them.</param>
/// <param name="Versioned">Whether the entities were read with their concurrency tokens, so that each carries its ETag.</param>
internal sealed record ExpandLevel(
    ODataEntitySet Set,
    IEdmEntitySetBase EdmSet,
    IReadOnlyList<WritableProperty> Properties,
    IReadOnlyList<ExpandBranch> Branches,
    bool Versioned);

/// <summary>
/// One expanded navigation of a level.
/// </summary>
/// <param name="Name">The navigation's name.</param>
/// <param name="IsCollection">Whether the navigation leads to a collection rather than a single entity.</param>
/// <param name="Child">What the writer writes of the related entities.</param>
/// <param name="Selection">The navigation as Core's projection reads it.</param>
/// <param name="Item">The parsed expansion, with its nested options.</param>
/// <param name="PageSize">The most related entities a collection writes per parent, before its next link; <see cref="int.MaxValue"/> for a reference, which is not paged.</param>
/// <param name="Get">
/// Reads the navigation from a parent of the level's type, through its typed descriptor, resolved once for the branch:
/// the related entity or <see langword="null"/> for a reference, the sequence of related entities for a collection.
/// </param>
internal sealed record ExpandBranch(
    string Name,
    bool IsCollection,
    ExpandLevel Child,
    NavigationSelection Selection,
    ExpandedNavigationSelectItem Item,
    int PageSize,
    Func<object, object?> Get);

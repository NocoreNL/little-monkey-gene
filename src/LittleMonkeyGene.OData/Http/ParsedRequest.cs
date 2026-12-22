using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// A request URL parsed against the EDM model and checked: its path, the parser that holds its query options, and the
/// facts about the path that dispatch and the handlers need.
/// </summary>
/// <param name="Parser">The parser, which holds the parsed query options.</param>
/// <param name="Path">The parsed path.</param>
/// <param name="Shape">The shape of the path, on which dispatch decides.</param>
/// <param name="Single">Whether the path, without a trailing <c>$count</c>, ends in a key or a single-valued
/// navigation.</param>
/// <param name="CountOnly">Whether the path ends in <c>$count</c>.</param>
/// <param name="Navigations">The number of navigation segments of the path.</param>
/// <param name="OperationSegment">The operation segment the path ends in, alone or followed by <c>$count</c>, or
/// <see langword="null"/>.</param>
/// <param name="Operation">The descriptor of the operation the path ends in, or <see langword="null"/>.</param>
/// <param name="RootSet">The entity set of a path that is an entity set alone, or an entity set and a key; otherwise
/// <see langword="null"/>.</param>
/// <param name="RootKey">The key of a path that is an entity set and a key; otherwise <see langword="null"/>.</param>
internal sealed record ParsedRequest(
    ODataUriParser Parser,
    ODataPath Path,
    RequestShape Shape,
    bool Single,
    bool CountOnly,
    int Navigations,
    ODataPathSegment? OperationSegment,
    ODataOperation? Operation,
    EntitySetSegment? RootSet,
    KeySegment? RootKey);

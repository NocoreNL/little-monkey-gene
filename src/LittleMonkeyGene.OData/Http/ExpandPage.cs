namespace LittleMonkeyGene;

/// <summary>
/// The page of an expanded collection under one parent.
/// </summary>
/// <param name="Children">The children to write: at most the collection's page.</param>
/// <param name="Next">The link to the rest, or <see langword="null"/> when nothing remains or its <c>$top</c> stops there.</param>
internal sealed record ExpandPage(IReadOnlyList<object> Children, Uri? Next);

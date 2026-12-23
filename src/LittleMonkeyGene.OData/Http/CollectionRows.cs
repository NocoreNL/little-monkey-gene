namespace LittleMonkeyGene;

/// <summary>
/// What <see cref="CollectionPage.ReadAsync"/> read of a collection: one page of rows, cut to its size.
/// </summary>
/// <typeparam name="TRow">The type of a row.</typeparam>
/// <param name="Rows">The rows of the page; none when only the count was asked for.</param>
/// <param name="NextLink">The link to the next page, or <see langword="null"/> when this is the last.</param>
/// <param name="Count">The count, when it was read: it is set when the page was read with <c>countOnly</c> or the window asks for <c>$count</c>, and only then.</param>
/// <param name="Window">The window the request asked for.</param>
/// <param name="Size">The size of the page.</param>
internal readonly record struct CollectionRows<TRow>(IReadOnlyList<TRow> Rows, Uri? NextLink, long? Count, ODataWindow Window, int Size);

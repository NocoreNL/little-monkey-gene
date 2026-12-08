namespace LittleMonkeyGene;

/// <summary>
/// Supplies the starting query of an entity's top-level reads, such as a view, raw SQL or another set, in place of
/// the entity set. The filters of the entity are applied on top of it, and its read is authorized, as for the set.
/// An entity has at most one source.
/// </summary>
/// <remarks>
/// The source applies to top-level reads only: lists, lookups, counts and composed reads of the entity set, the
/// sets an operation reads through <see cref="FunctionContext.Query"/>, and the collection a function is bound to
/// when the call gives none. In a path such as <c>Categories(1)/Products(2)</c> the parent's read is a top-level read
/// of the parent, which starts from the parent's source; the entities reached from it come from the navigation.
/// Entities reached through a navigation come from the navigation, write and action targets are located through the
/// set, and what an operation returns is read again from the set. A source must therefore never be used to restrict
/// rows; that is what filters are for. Its query must start from
/// <see cref="HookContext.DbContext"/>, and must not use <c>Include</c>, <c>ThenInclude</c> or
/// <c>IgnoreQueryFilters</c>.
/// </remarks>
/// <typeparam name="T">The entity type the source yields.</typeparam>
public interface IQuerySource<T>
    where T : class
{
    /// <summary>
    /// Gives the starting query of a top-level read.
    /// </summary>
    /// <param name="context">The read, at the root: its <see cref="ReadContext.Operation"/> is <see cref="Operation.Read"/> and its <see cref="ReadContext.Path"/> is empty.</param>
    /// <returns>The query, over <see cref="HookContext.DbContext"/>.</returns>
    IQueryable<T> Source(ReadContext context);
}

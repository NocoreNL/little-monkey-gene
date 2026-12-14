using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Plain static wrappers over the LINQ and Entity Framework Core operators the pipeline composes onto queries. They
/// carry no trimming or AOT annotations and add nothing to the operators they call; not every query goes through
/// them (the concurrency token read after a write calls <c>IgnoreQueryFilters</c> directly).
/// </summary>
internal static class QueryOperators
{
    internal static IQueryable<T> Where<T>(IQueryable<T> source, Expression<Func<T, bool>> predicate)
        => source.Where(predicate);

    internal static IQueryable<TChild> SelectMany<TParent, TChild>(
        IQueryable<TParent> source,
        Expression<Func<TParent, IEnumerable<TChild>>> collection)
        => source.SelectMany(collection);

    internal static IQueryable<TChild> Select<TParent, TChild>(
        IQueryable<TParent> source,
        Expression<Func<TParent, TChild>> reference)
        => source.Select(reference);

    internal static IQueryable<T> AsNoTracking<T>(IQueryable<T> source)
        where T : class
        => EntityFrameworkQueryableExtensions.AsNoTracking(source);

    /// <summary>
    /// Leaves out the navigations the model auto-includes: they would be loaded without their target's filters and
    /// read authorization.
    /// </summary>
    internal static IQueryable<T> IgnoreAutoIncludes<T>(IQueryable<T> source)
        where T : class
        => EntityFrameworkQueryableExtensions.IgnoreAutoIncludes(source);

    internal static IQueryable<T> AsTracking<T>(IQueryable<T> source)
        where T : class
        => EntityFrameworkQueryableExtensions.AsTracking(source);

    internal static IOrderedQueryable<T> OrderBy<T, TKey>(IQueryable<T> source, Expression<Func<T, TKey>> key)
        => source.OrderBy(key);

    internal static IOrderedQueryable<T> OrderByDescending<T, TKey>(IQueryable<T> source, Expression<Func<T, TKey>> key)
        => source.OrderByDescending(key);

    internal static IOrderedQueryable<T> ThenBy<T, TKey>(IOrderedQueryable<T> source, Expression<Func<T, TKey>> key)
        => source.ThenBy(key);

    internal static IOrderedQueryable<T> ThenByDescending<T, TKey>(IOrderedQueryable<T> source, Expression<Func<T, TKey>> key)
        => source.ThenByDescending(key);

    internal static IQueryable<T> Skip<T>(IQueryable<T> source, int count) => source.Skip(count);

    internal static IQueryable<T> Take<T>(IQueryable<T> source, int count) => source.Take(count);

    internal static Task<T?> FirstOrDefaultAsync<T>(IQueryable<T> source, CancellationToken cancellationToken)
        => EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(source, cancellationToken);

    internal static Task<int> CountAsync<T>(IQueryable<T> source, CancellationToken cancellationToken)
        => EntityFrameworkQueryableExtensions.CountAsync(source, cancellationToken);

    internal static Task<bool> AnyAsync<T>(IQueryable<T> source, CancellationToken cancellationToken)
        => EntityFrameworkQueryableExtensions.AnyAsync(source, cancellationToken);

    internal static Task<List<T>> ToListAsync<T>(IQueryable<T> source, CancellationToken cancellationToken)
        => EntityFrameworkQueryableExtensions.ToListAsync(source, cancellationToken);
}

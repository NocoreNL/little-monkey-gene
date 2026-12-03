using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The LINQ operators the pipeline composes onto Entity Framework Core queries, gathered in one place so that
/// their trimming and AOT annotations are handled once.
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

    internal static Task<List<T>> ToListAsync<T>(IQueryable<T> source, CancellationToken cancellationToken)
        => EntityFrameworkQueryableExtensions.ToListAsync(source, cancellationToken);
}

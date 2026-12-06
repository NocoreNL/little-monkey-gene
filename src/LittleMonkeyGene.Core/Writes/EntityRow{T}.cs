using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// An entity as an untracked read gives it, with the values of its concurrency tokens read beside it in the database,
/// shadow tokens included.
/// </summary>
/// <typeparam name="T">The entity type.</typeparam>
/// <param name="Item">The entity.</param>
/// <param name="Tokens">The token values, in model order; <see langword="null"/> when the type has no tokens.</param>
internal sealed record EntityRow<T>(T Item, TokenValues? Tokens)
    where T : class
{
    // e => new EntityRow<T>(e, null), created by the compiler, so that the constructor is known without dynamic code;
    // Select gives it the token reader.
    private static readonly Expression<Func<T, EntityRow<T>>> Template = e => new EntityRow<T>(e, null);

    /// <summary>
    /// Pairs each entity of a query with the values of its concurrency tokens.
    /// </summary>
    /// <param name="query">The entities.</param>
    /// <param name="tokens">The token properties of <typeparamref name="T"/>, as <see cref="ConcurrencyTokens.Of"/> gives them.</param>
    /// <returns>The rows.</returns>
    internal static IQueryable<EntityRow<T>> Select(IQueryable<T> query, IReadOnlyList<IProperty> tokens)
    {
        var entity = Template.Parameters[0];
        var construction = (NewExpression)Template.Body;
        var values = ConcurrencyTokens.Body(entity, tokens);
        return QueryOperators.Select(
            query,
            Expression.Lambda<Func<T, EntityRow<T>>>(construction.Update([entity, values]), entity));
    }
}

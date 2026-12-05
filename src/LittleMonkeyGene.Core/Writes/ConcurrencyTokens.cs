using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Finds the concurrency tokens of an entity type and reads their values in the database, shadow tokens included.
/// </summary>
internal static class ConcurrencyTokens
{
    // new object?[] { ... }, created by the compiler in a C# expression template, so that its array type exists
    // without dynamic code; Update gives it other elements.
    private static readonly NewArrayExpression ArrayTemplate = (NewArrayExpression)ArrayLambda.Body;

    private static Expression<Func<object?[]>> ArrayLambda => () => new object?[] { null };

    /// <summary>
    /// Gives the concurrency-token properties of an entity type, in model order, shadow properties included.
    /// </summary>
    /// <param name="type">The entity type.</param>
    /// <returns>The token properties; empty when the type has none.</returns>
    internal static IReadOnlyList<IProperty> Of(IEntityType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return [.. type.GetProperties().Where(p => p.IsConcurrencyToken)];
    }

    /// <summary>
    /// Builds <c>e =&gt; new object?[] { EF.Property&lt;object&gt;(e, "N1"), ... }</c>, which reads the given
    /// tokens in the database, without generic instantiation at run time.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="tokens">The token properties, as <see cref="Of"/> gives them.</param>
    /// <returns>The reader; its array holds one value per token, in the order given.</returns>
    internal static Expression<Func<T, object?[]>> Reader<T>(IReadOnlyList<IProperty> tokens)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var entity = Expression.Parameter(typeof(T), "e");
        return Expression.Lambda<Func<T, object?[]>>(
            ArrayTemplate.Update(tokens.Select(t => EfProperty.Call(entity, t.Name))),
            entity);
    }
}

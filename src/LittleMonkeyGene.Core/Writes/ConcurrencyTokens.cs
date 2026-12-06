using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Finds the concurrency tokens of an entity type and reads their values in the database, shadow tokens included.
/// </summary>
internal static class ConcurrencyTokens
{
    // new TokenValues(value, next), created by the compiler in a C# expression template, so that the constructor is
    // found without reflection; Update gives it other arguments. An array initializer would need dynamic code.
    private static readonly NewExpression NodeTemplate = (NewExpression)NodeLambda.Body;

    private static Expression<Func<object?, TokenValues?, TokenValues>> NodeLambda => (value, next) => new TokenValues(value, next);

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
    /// Gives the concurrency token of an entity from its own properties, without touching the database: the tokens of
    /// <typeparamref name="T"/>, the set's type, as a read through its set gives them, whatever the entity's own type.
    /// </summary>
    /// <typeparam name="T">The entity type of the set the token is for.</typeparam>
    /// <param name="model">The Entity Framework Core model.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="contextName">The name of the database context, for the message.</param>
    /// <returns>The token.</returns>
    /// <exception cref="ArgumentException">
    /// <typeparamref name="T"/> is not an entity type of the model, or has no concurrency tokens.
    /// </exception>
    /// <exception cref="InvalidOperationException">A concurrency token of <typeparamref name="T"/> is a shadow property.</exception>
    internal static ConcurrencyToken TokenOf<T>(IModel model, T entity, string contextName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var type = EntityModelIndex.For(model).FindEntityType(typeof(T))
            ?? throw new ArgumentException($"{typeof(T).Name} is not an entity type of {contextName}.", nameof(entity));
        var tokens = Of(type);
        if (tokens.Count == 0)
        {
            throw new ArgumentException($"{type.ClrType.Name} has no concurrency token.", nameof(entity));
        }

        if (tokens.FirstOrDefault(t => t.IsShadowProperty()) is { } shadow)
        {
            throw new InvalidOperationException(
                $"The concurrency token '{shadow.Name}' of {type.ClrType.Name} is a shadow property, which the entity does not carry; "
                + "read the entity with WithConcurrencyTokens to get its token.");
        }

        return ConcurrencyToken.From([.. tokens.Select(t => t.GetGetter().GetClrValue(entity))]);
    }

    /// <summary>
    /// Builds <c>e =&gt; new TokenValues(EF.Property&lt;object&gt;(e, "N1"), new TokenValues(...))</c>, which reads the
    /// given tokens in the database, without generic instantiation or dynamic code at run time.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="tokens">The token properties, as <see cref="Of"/> gives them.</param>
    /// <returns>The reader; its values hold one value per token, in the order given, and are <see langword="null"/>
    /// when no tokens are given.</returns>
    internal static Expression<Func<T, TokenValues?>> Reader<T>(IReadOnlyList<IProperty> tokens)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var entity = Expression.Parameter(typeof(T), "e");
        return Expression.Lambda<Func<T, TokenValues?>>(Body(entity, tokens), entity);
    }

    /// <summary>
    /// Builds <c>new TokenValues(EF.Property&lt;object&gt;(entity, "N1"), new TokenValues(...))</c> over any expression of
    /// an entity, such as an element of a nested collection, without generic instantiation or dynamic code at run time.
    /// </summary>
    /// <param name="entity">The entity expression whose tokens are read.</param>
    /// <param name="tokens">The token properties of its entity type, as <see cref="Of"/> gives them.</param>
    /// <returns>The values, typed <see cref="TokenValues"/>: one value per token, in the order given; a
    /// <see langword="null"/> constant when no tokens are given.</returns>
    internal static Expression Body(Expression entity, IReadOnlyList<IProperty> tokens)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(tokens);
        Expression values = Expression.Constant(null, typeof(TokenValues));
        for (var i = tokens.Count - 1; i >= 0; i--)
        {
            values = NodeTemplate.Update([EfProperty.Call(entity, tokens[i].Name), values]);
        }

        return values;
    }
}

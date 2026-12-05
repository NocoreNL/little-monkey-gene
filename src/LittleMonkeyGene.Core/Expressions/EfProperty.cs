using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Builds <c>EF.Property&lt;object&gt;(e, name)</c> calls, which read any mapped property, shadow ones included,
/// of an entity whose CLR type the core does not know, and need no generic instantiation at run time.
/// </summary>
internal static class EfProperty
{
    // EF.Property<object>, closed by the compiler in a C# expression template.
    private static readonly MethodInfo PropertyMethod = ((MethodCallExpression)PropertyTemplate.Body).Method;

    private static Expression<Func<object, object>> PropertyTemplate => e => EF.Property<object>(e, string.Empty);

    /// <summary>
    /// Builds <c>EF.Property&lt;object&gt;(entity, name)</c>.
    /// </summary>
    /// <param name="entity">The entity expression, such as a lambda parameter.</param>
    /// <param name="name">The name of the property in the EF model.</param>
    /// <returns>The call, typed <see cref="object"/>.</returns>
    internal static MethodCallExpression Call(Expression entity, string name)
        => Expression.Call(PropertyMethod, entity, Expression.Constant(name));
}

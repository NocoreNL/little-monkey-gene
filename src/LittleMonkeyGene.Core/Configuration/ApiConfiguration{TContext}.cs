using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Declares the exclusions from the API surface of a database context, in
/// <see cref="IConfigureApi{TContext}.ConfigureApi"/>. Each lambda must be a plain property access on its parameter;
/// it is read once, when the model is built.
/// </summary>
/// <typeparam name="TContext">The database context.</typeparam>
public sealed class ApiConfiguration<TContext>
    where TContext : DbContext
{
    private readonly ApiConfigurationRecord _record;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApiConfiguration{TContext}"/> class that records into
    /// <paramref name="record"/>. Generated code calls this.
    /// </summary>
    /// <param name="record">The record to fill.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public ApiConfiguration(ApiConfigurationRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _record = record;
    }

    /// <summary>
    /// Leaves an entity set and its entity type out of the API entirely. Navigations to the type are left out too.
    /// </summary>
    /// <typeparam name="TEntity">The entity type of the set.</typeparam>
    /// <param name="set">The set property of the context, as in <c>db =&gt; db.AuditEntries</c>.</param>
    /// <returns>This configuration.</returns>
    /// <exception cref="ArgumentException"><paramref name="set"/> is not a property of the context.</exception>
    public ApiConfiguration<TContext> Hide<TEntity>(Expression<Func<TContext, DbSet<TEntity>>> set)
        where TEntity : class
    {
        _record.HiddenSets.Add(new ConfiguredSet(PropertyName(set), typeof(TEntity)));
        return this;
    }

    /// <summary>
    /// Keeps an entity type in the API but without a top-level set: it is reachable only through navigations.
    /// </summary>
    /// <typeparam name="TEntity">The entity type of the set.</typeparam>
    /// <param name="set">The set property of the context, as in <c>db =&gt; db.OrderLines</c>.</param>
    /// <returns>This configuration.</returns>
    /// <exception cref="ArgumentException"><paramref name="set"/> is not a property of the context.</exception>
    public ApiConfiguration<TContext> NestedOnly<TEntity>(Expression<Func<TContext, DbSet<TEntity>>> set)
        where TEntity : class
    {
        _record.NestedOnlySets.Add(new ConfiguredSet(PropertyName(set), typeof(TEntity)));
        return this;
    }

    /// <summary>
    /// Leaves one navigation or scalar property out of the API, on the entity type and on every type derived from it.
    /// A hidden property is left out of every surface, the in-process API included; hooks and the database context
    /// still see it.
    /// </summary>
    /// <typeparam name="TEntity">
    /// The entity type that declares the member: for a navigation the top-most one with a set, for a property the one
    /// the EF Core model declares it on. Naming a derived type instead stops the model build or the startup validation.
    /// </typeparam>
    /// <param name="member">
    /// The navigation or property, as in <c>o =&gt; o.InternalNotes</c> or <c>p =&gt; p.CostPrice</c>. A key, a
    /// foreign key property, a concurrency token, a member of an owned type, a property of a keyless entity type and
    /// a property declared on a base type of <typeparamref name="TEntity"/> (hide it on that base type) cannot be
    /// hidden; the startup validation refuses them.
    /// </param>
    /// <returns>This configuration.</returns>
    /// <exception cref="ArgumentException"><paramref name="member"/> is not a property of the entity.</exception>
    public ApiConfiguration<TContext> Hide<TEntity>(Expression<Func<TEntity, object?>> member)
        where TEntity : class
    {
        _record.HiddenMembers.Add(new ConfiguredMember(typeof(TEntity), PropertyName(member)));
        return this;
    }

    private static string PropertyName(LambdaExpression lambda)
    {
        ArgumentNullException.ThrowIfNull(lambda);

        // A value-typed property is boxed to object, which wraps the access in a conversion to object. Any other
        // conversion is not a plain property access.
        var body = lambda.Body is UnaryExpression { NodeType: ExpressionType.Convert } convert && convert.Type == typeof(object)
            ? convert.Operand
            : lambda.Body;
        if (body is MemberExpression { Member: PropertyInfo property } member && member.Expression == lambda.Parameters[0])
        {
            return property.Name;
        }

        throw new ArgumentException($"ConfigureApi: '{lambda}' is not a property of the context or entity.");
    }
}

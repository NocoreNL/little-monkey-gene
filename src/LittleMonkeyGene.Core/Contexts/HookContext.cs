using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The information every hook receives about the operation it takes part in.
/// </summary>
public abstract class HookContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="HookContext"/> class. Only the library creates one.
    /// </summary>
    private protected HookContext()
    {
    }

    /// <summary>
    /// Gets the caller on whose behalf the operation runs.
    /// </summary>
    public required ClaimsPrincipal User { get; init; }

    /// <summary>
    /// Gets the database context of the current operation. Hooks must use this instance rather than an injected one.
    /// </summary>
    public required DbContext DbContext { get; init; }

    /// <summary>
    /// Gets the entity type the hook is being invoked for.
    /// </summary>
    public required Type EntityType { get; init; }

    /// <summary>
    /// Gets the token that signals cancellation of the request.
    /// </summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>
    /// Gets the operation (function or action) this hook runs inside, or <see langword="null"/> when it runs for a plain read or write.
    /// </summary>
    public Invocation? Invocation { get; internal init; }

    /// <summary>
    /// Gets a bag in which hooks can share values for the duration of the operation.
    /// </summary>
    public IDictionary<object, object?> Items { get; init; } = new Dictionary<object, object?>();

    /// <summary>
    /// Gets a set of the current operation's database context, for use in subqueries and further changes.
    /// </summary>
    /// <typeparam name="TEntity">The entity type of the set.</typeparam>
    /// <returns>The set for <typeparamref name="TEntity"/>.</returns>
    public DbSet<TEntity> Set<[DynamicallyAccessedMembers(Trimming.EntityMembers)] TEntity>()
        where TEntity : class
        => DbContext.Set<TEntity>();
}

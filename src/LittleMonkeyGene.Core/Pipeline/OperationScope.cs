using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene;

/// <summary>
/// What one call into the pipeline runs with: the request's services, the operation's own database context and the caller.
/// </summary>
/// <param name="Services">The service provider of the current request, from which hooks are resolved.</param>
/// <param name="DbContext">The database context of this operation.</param>
/// <param name="User">The caller.</param>
internal sealed record OperationScope(IServiceProvider Services, DbContext DbContext, ClaimsPrincipal User)
{
    /// <summary>
    /// Gets the operation the call runs inside, or <see langword="null"/> outside an operation. Hook contexts carry it as <see cref="HookContext.Invocation"/>.
    /// </summary>
    public Invocation? Invocation { get; init; }

    /// <summary>
    /// Gets the unit of work the call's writes run inside, or <see langword="null"/> when each write owns its
    /// transaction. Inside a unit a write neither opens nor commits a transaction, and its after-commit hooks are queued.
    /// </summary>
    public UnitOfWork? Unit { get; init; }

    /// <summary>
    /// Gets the bag every hook of this operation shares through <see cref="HookContext.Items"/>.
    /// </summary>
    public IDictionary<object, object?> Items { get; init; } = new Dictionary<object, object?>();

    /// <summary>
    /// Gets the logger of the runner the call runs on, which receives what must not change a result, or
    /// <see langword="null"/>.
    /// </summary>
    public ILogger? Logger { get; init; }
}

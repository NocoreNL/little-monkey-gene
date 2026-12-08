using System.Linq.Expressions;

namespace LittleMonkeyGene.Samples.Tenancy;

/// <summary>
/// An entity that belongs to one tenant. The hooks written for it, <see cref="TenantFilter"/>,
/// <see cref="TenantStamp"/> and <see cref="TenantCheck"/>, apply to every exposed entity that implements it, in every
/// context whose project references this one.
/// </summary>
public interface ITenantOwned
{
    /// <summary>
    /// Gets or sets the tenant the entity belongs to.
    /// </summary>
    int TenantId { get; set; }
}

/// <summary>
/// The tenant of a request, taken from the <c>X-Tenant</c> header.
/// </summary>
/// <param name="Id">The tenant's number.</param>
public sealed record Tenant(int Id);

/// <summary>
/// The tenant of the current scope, set by <see cref="TenantContext"/>.
/// </summary>
public sealed class CurrentTenant
{
    /// <summary>
    /// Gets or sets the tenant's number.
    /// </summary>
    public int Id { get; set; }
}

/// <summary>
/// Makes the caller's tenant the scope's tenant. It only sets a value, so running it twice is harmless.
/// </summary>
/// <param name="current">The scope's tenant.</param>
public sealed class TenantContext(CurrentTenant current) : ICallerContext<Tenant>
{
    /// <inheritdoc/>
    public ValueTask Apply(Tenant value, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(value);
        current.Id = value.Id;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Shows every tenant-owned entity to its own tenant only.
/// </summary>
/// <param name="tenant">The scope's tenant.</param>
public sealed class TenantFilter(CurrentTenant tenant) : IFilter<ITenantOwned>
{
    /// <inheritdoc/>
    public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId == tenant.Id;
}

/// <summary>
/// Gives a new tenant-owned entity the caller's tenant when the client left the tenant out. Read filters do not apply
/// to writes, so tenant ownership on insert is a hook's job. It is written for <see cref="ITenantOwned"/>, so the
/// generator registers it on every exposed set whose type implements it, and a tenant-owned set added later is covered
/// without another registration.
/// </summary>
/// <param name="tenant">The scope's tenant.</param>
public sealed class TenantStamp(CurrentTenant tenant) : IBeforeInsert<ITenantOwned>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> BeforeInsert(ITenantOwned item, WriteContext<ITenantOwned> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.TenantId == 0)
        {
            item.TenantId = tenant.Id;
        }

        return HookResult.Continue;
    }
}

/// <summary>
/// Keeps a tenant-owned entity in the caller's tenant: an insert that names another tenant is refused, so that a
/// client cannot insert into another tenant, and so is an update or replace that changes the tenant, which would move
/// the entity out of the caller's reach (or orphan it with tenant 0). Like <see cref="TenantStamp"/> it is written for
/// <see cref="ITenantOwned"/>; <see cref="HookContext.EntityType"/> names the entity it runs for.
/// </summary>
/// <param name="tenant">The scope's tenant.</param>
public sealed class TenantCheck(CurrentTenant tenant) : IValidate<ITenantOwned>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Validate(ITenantOwned item, WriteContext<ITenantOwned> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        var entity = context.EntityType.Name.ToLowerInvariant();
        return context.Operation switch
        {
            Operation.Insert when item.TenantId != 0 && item.TenantId != tenant.Id
                => HookResult.Reject(ProblemKind.Invalid, $"A {entity} can only be added to your own tenant."),
            Operation.Update when context.ChangedProperties.Contains(nameof(ITenantOwned.TenantId))
                => HookResult.Reject(ProblemKind.Invalid, $"The tenant of a {entity} cannot be changed."),
            _ => HookResult.Continue,
        };
    }
}

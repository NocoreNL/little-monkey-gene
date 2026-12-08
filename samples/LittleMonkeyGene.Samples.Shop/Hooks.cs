using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Samples.Shop;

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
/// Hides retired products from every read.
/// </summary>
public sealed class RetiredHiddenFilter : IFilter<Product>
{
    /// <inheritdoc/>
    public Expression<Func<Product, bool>> Filter(ReadContext context) => p => p.Status != ProductStatus.Retired;
}

/// <summary>
/// Hides the archive category from every read, so that a product in it has a category nobody can see.
/// </summary>
public sealed class ArchivedCategoryFilter : IFilter<Category>
{
    /// <summary>
    /// The name of the hidden category.
    /// </summary>
    public const string ArchiveName = "Archive";

    /// <inheritdoc/>
    public Expression<Func<Category, bool>> Filter(ReadContext context) => c => c.Name != ArchiveName;
}

/// <summary>
/// Lets signed-in users only work with products.
/// </summary>
public sealed class ProductAuthorizer : IAuthorize<Product>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.Identity?.IsAuthenticated == true
            ? HookResult.Continue
            : HookResult.Reject(ProblemKind.Forbidden, "Sign in to work with products.");
    }
}

/// <summary>
/// Refuses negative prices.
/// </summary>
public sealed class PriceValidator : IValidate<Product>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Validate(Product item, WriteContext<Product> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Price < 0 ? HookResult.Reject(ProblemKind.Invalid, "The price cannot be negative.") : HookResult.Continue;
    }
}

/// <summary>
/// Gives a new tenant-owned entity, a product or a supplier, the caller's tenant when the client left the tenant out.
/// Read filters do not apply to writes, so tenant ownership on insert is a hook's job. It is written for
/// <see cref="ITenantOwned"/>, so the generator registers it on every exposed set whose type implements it, and a
/// tenant-owned set added later is covered without another registration.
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
/// Makes <see cref="Discontinue"/> the only update through the pipeline that can change
/// <see cref="Product.Discontinued"/>: any other update or replace that changes it, a plain one or one made inside
/// another operation, is refused. The test is by operation type, so a rename of the action is a compile error here.
/// </summary>
/// <remarks>
/// It is an update hook, so it does not cover an insert, which may give a new product <c>Discontinued</c>, nor a
/// direct write through an action's <see cref="ActionContext.Db"/>, which runs no hooks.
/// </remarks>
public sealed class DiscontinuedOnlyThroughAction : IBeforeUpdate<Product>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> BeforeUpdate(Product item, WriteContext<Product> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.ChangedProperties.Contains(nameof(Product.Discontinued)) && context.Invocation?.Is<Discontinue>() != true
            ? HookResult.Reject(ProblemKind.Forbidden, "A product is discontinued through the Discontinue action only.")
            : HookResult.Continue;
    }
}

/// <summary>
/// Keeps a tenant-owned entity, a product or a supplier, in the caller's tenant: an insert that names another tenant is
/// refused, so that a client cannot insert into another tenant, and so is an update or replace that changes the tenant,
/// which would move the entity out of the caller's reach (or orphan it with tenant 0). Like <see cref="TenantStamp"/>
/// it is written for <see cref="ITenantOwned"/>; <see cref="HookContext.EntityType"/> names the entity it runs for.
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

/// <summary>
/// Refuses a stock level for a product the caller cannot see. Stock levels belong to no tenant, and read filters do
/// not apply to writes, so without this a write could add stock to another tenant's product. Clients cannot write
/// stock levels, which are nested-only (<see cref="ShopContext.ConfigureApi"/>), but an operation can through its
/// <see cref="ActionContext.Api"/>, as <see cref="RestockAll"/> does, and this check holds there. The product is
/// looked up with the same conditions as the read filters on <see cref="Product"/> (<see cref="TenantFilter"/> and
/// <see cref="RetiredHiddenFilter"/>), so a hidden product and a missing one are refused alike.
/// </summary>
/// <remarks>
/// The conditions are a hand-written copy of those filters and must mirror them: a change to
/// <see cref="TenantFilter"/> or <see cref="RetiredHiddenFilter"/>, or a new read filter on <see cref="Product"/>, must
/// be made here too. Hooks get no request-scoped caller to read through, by design, so the check cannot ask the API
/// what the caller sees. A test holds the copy to the filters: for every seeded product and both tenants, this check
/// accepts exactly the products the in-process API shows.
/// </remarks>
/// <param name="tenant">The scope's tenant.</param>
public sealed class StockLevelProductCheck(CurrentTenant tenant) : IValidate<StockLevel>
{
    /// <inheritdoc/>
    public async ValueTask<HookResult> Validate(StockLevel item, WriteContext<StockLevel> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);

        // Mirrors TenantFilter (p.TenantId == tenant.Id) and RetiredHiddenFilter (p.Status != Retired); keep in step.
        var visible = await context.Set<Product>().AnyAsync(
            p => p.Id == item.ProductId && p.TenantId == tenant.Id && p.Status != ProductStatus.Retired,
            context.CancellationToken);
        return visible ? HookResult.Continue : HookResult.Reject(ProblemKind.Invalid, "The product does not exist.");
    }
}

/// <summary>
/// Trims a supplier's name on every update, and refuses an empty one. Suppliers are not the dependent end of any
/// cascading relationship, so they can have update hooks without tripping the startup check on cascades.
/// </summary>
public sealed class SupplierNameNormalizer : IBeforeUpdate<Supplier>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> BeforeUpdate(Supplier item, WriteContext<Supplier> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Name = item.Name.Trim();
        return item.Name.Length == 0
            ? HookResult.Reject(ProblemKind.Invalid, "A supplier needs a name.")
            : HookResult.Continue;
    }
}

/// <summary>
/// Gives a supplier a new shadow <c>Version</c>, its concurrency token, on every insert and update. On insert the
/// version is set after <c>next</c> has staged the supplier, because a before-insert step runs while the supplier is
/// not tracked yet; on update it is set before staging, on the supplier Core has loaded.
/// </summary>
public sealed class SupplierVersionStamp : IAroundInsert<Supplier>, IBeforeUpdate<Supplier>
{
    /// <summary>
    /// The name of the shadow property that holds a supplier's version.
    /// </summary>
    public const string VersionProperty = "Version";

    /// <inheritdoc/>
    public async ValueTask<HookResult> AroundInsert(Supplier item, WriteContext<Supplier> context, WriteStep next)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var result = await next();
        if (!result.IsRejected)
        {
            Stamp(item, context);
        }

        return result;
    }

    /// <inheritdoc/>
    public ValueTask<HookResult> BeforeUpdate(Supplier item, WriteContext<Supplier> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        Stamp(item, context);
        return HookResult.Continue;
    }

    private static void Stamp(Supplier item, WriteContext<Supplier> context)
        => context.DbContext.Entry(item).Property(VersionProperty).CurrentValue = Guid.NewGuid();
}

/// <summary>
/// Deletes a supplier softly: it is archived instead of removed, and <see cref="ArchivedSupplierFilter"/> hides it.
/// <c>next</c> is not called, so the row stays.
/// </summary>
public sealed class SupplierArchive : IAroundDelete<Supplier>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> AroundDelete(Supplier item, WriteContext<Supplier> context, WriteStep next)
    {
        ArgumentNullException.ThrowIfNull(item);
        item.Archive();
        return HookResult.Continue;
    }
}

/// <summary>
/// Hides archived suppliers from every read, so that an archived supplier answers like a missing one.
/// </summary>
public sealed class ArchivedSupplierFilter : IFilter<Supplier>
{
    /// <inheritdoc/>
    public Expression<Func<Supplier, bool>> Filter(ReadContext context) => s => !s.Archived;
}

/// <summary>
/// Records every update of a product in the audit trail, <see cref="ShopContext.AuditEntries"/>, which the API hides:
/// clients cannot read or change it, while a hook stages entries in it through the database context as usual. It is
/// an after-step, so the entry is saved in the update's own transaction: an update that is rolled back, by a later
/// step or a failed save, leaves no entry, and a committed one always has its entry. Like every hook it only stages
/// the change; the pipeline saves it.
/// </summary>
public sealed class ProductAudit : IAfterUpdate<Product>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> AfterUpdate(Product item, WriteContext<Product> context)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(context);
        context.Set<AuditEntry>().Add(new AuditEntry
        {
            ProductId = item.Id,
            Changed = string.Join(",", context.ChangedProperties.Order(StringComparer.Ordinal)),
            User = context.User.Identity?.Name,
            At = DateTimeOffset.UtcNow,
        });
        return HookResult.Continue;
    }
}

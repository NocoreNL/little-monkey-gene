using System.Linq.Expressions;
using LittleMonkeyGene.Samples.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Samples.Shop;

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
/// Starts every top-level read of suppliers (the list, its count, a lookup by code, and the suppliers an operation
/// reads through <see cref="FunctionContext.Query"/>) from the <c>SupplierList</c> view, which
/// <see cref="ShopDatabase"/> creates beside the tables. The view selects every column of <c>Suppliers</c>,
/// <c>TenantId</c> included, so <see cref="TenantFilter"/> and <see cref="ArchivedSupplierFilter"/> apply on top of it as
/// they do on the table.
/// </summary>
/// <remarks>
/// A source never restricts rows: writes and their targets go through the table, so a source that left rows out would
/// hide from reads what a <c>PATCH</c> still finds. Restrictions stay in filters. The query starts from the
/// operation's own context, <see cref="HookContext.DbContext"/>, as a source must.
/// </remarks>
public sealed class SupplierSource : IQuerySource<Supplier>
{
    /// <inheritdoc/>
    public IQueryable<Supplier> Source(ReadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Double quotes name the view on SQLite and PostgreSQL, and on SQL Server with QUOTED_IDENTIFIER on, its default.
        return context.DbContext.Set<Supplier>().FromSql($"""SELECT * FROM "SupplierList" """);
    }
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

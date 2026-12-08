using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// The arguments of <see cref="CheapProducts"/>.
/// </summary>
/// <param name="MaxPrice">The highest price a cheap product has.</param>
public sealed record CheapProductsArgs(double MaxPrice);

/// <summary>
/// The products that cost at most a given price: a composable function, so a caller can filter, order, page and
/// expand its result like a set, and the products' own filters apply on top.
/// </summary>
public sealed class CheapProducts : IFunction<CheapProductsArgs, IQueryable<Product>>
{
    /// <inheritdoc/>
    public IQueryable<Product> Invoke(CheapProductsArgs args, FunctionContext context)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);
        return context.Query.Set<Product>().Where(p => p.Price <= args.MaxPrice);
    }
}

/// <summary>
/// What <see cref="CategorySummary"/> tells about a category, a record without a key.
/// </summary>
/// <param name="Products">The number of products in the category the caller sees.</param>
/// <param name="AveragePrice">Their average price; 0 when there are none.</param>
public sealed record CategoryStats(int Products, double AveragePrice);

/// <summary>
/// Sums up the products of one category, counting only those the caller sees: it reads them through
/// <see cref="FunctionContext.Api"/>, which applies every filter of <see cref="Product"/> and authorizes the read.
/// </summary>
/// <remarks>
/// It is asynchronous because <see cref="FunctionContext.Api"/> is. A caller the read is not authorized for (see
/// <see cref="ProductAuthorizer"/>) makes the read fail, and a failed read through <see cref="FunctionContext.Api"/>
/// fails the function with the read's problem, so reading its value here is safe.
/// </remarks>
public sealed class CategorySummary : IAsyncBoundFunction<Category, NoArgs, CategoryStats>
{
    /// <inheritdoc/>
    public async ValueTask<CategoryStats> InvokeAsync(Category entity, NoArgs args, FunctionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(context);
        var categoryId = entity.Id;
        var products = await context.Api.Query<Product>().Where(p => p.CategoryId == categoryId).ToListAsync(cancellationToken);
        var prices = products.Value.Select(p => p.Price).ToList();
        return new CategoryStats(prices.Count, prices.Count == 0 ? 0 : prices.Average());
    }
}

/// <summary>
/// The arguments of <see cref="PriceCount"/>.
/// </summary>
/// <param name="MinPrice">The lowest price a counted product has.</param>
public sealed record PriceCountArgs(double MinPrice);

/// <summary>
/// Counts the products the caller sees that cost at least a given price: a function with a scalar result.
/// </summary>
public sealed class PriceCount : IFunction<PriceCountArgs, int>
{
    /// <inheritdoc/>
    public int Invoke(PriceCountArgs args, FunctionContext context)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);
        return context.Query.Set<Product>().Count(p => p.Price >= args.MinPrice);
    }
}

/// <summary>
/// The arguments of <see cref="Discontinue"/>.
/// </summary>
/// <param name="Reason">Why the product is discontinued; it is logged after the commit.</param>
public sealed record DiscontinueArgs(string Reason);

/// <summary>
/// Discontinues one product. It is the only update through the pipeline that can change
/// <see cref="Product.Discontinued"/>: <see cref="DiscontinuedOnlyThroughAction"/> refuses the change in any other
/// update (inserts and direct writes through <see cref="ActionContext.Db"/> are not covered). The change goes through
/// <see cref="ActionContext.Api"/>, so the product's update hooks run, and they see this action as the
/// <see cref="HookContext.Invocation"/>.
/// </summary>
/// <param name="logger">The logger the reason goes to.</param>
public sealed partial class Discontinue(ILogger<Discontinue> logger) : IBoundAction<Product, DiscontinueArgs, Product>
{
    /// <inheritdoc/>
    public async ValueTask<ApiResult<Product>> InvokeAsync(Product entity, DiscontinueArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(args.Reason))
        {
            return new Problem(ProblemKind.Invalid, "Give a reason to discontinue the product.");
        }

        var updated = await context.Api.UpdateAsync<Product>(entity.Id, c => c.Set(p => p.Discontinued, true), cancellationToken: cancellationToken);
        if (!updated.IsSuccess)
        {
            return updated.Problem!;
        }

        var id = entity.Id;
        var reason = args.Reason;
        context.AfterCommit(_ =>
        {
            Discontinued(logger, id, reason);
            return ValueTask.CompletedTask;
        });
        return updated.Value.Item;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Product {Id} is discontinued: {Reason}")]
    private static partial void Discontinued(ILogger logger, int id, string reason);
}

/// <summary>
/// Lets signed-in users only discontinue products. <see cref="ProductAuthorizer"/>, the bound type's authorizer,
/// runs as well.
/// </summary>
public sealed class DiscontinueAuthorizer : IAuthorize<Discontinue>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.Identity?.IsAuthenticated == true
            ? HookResult.Continue
            : HookResult.Reject(ProblemKind.Forbidden, "Sign in to discontinue products.");
    }
}

/// <summary>
/// Deletes the discontinued products among those it is bound to, which are the products the caller sees, and returns
/// how many it deleted. It deletes in the database with <c>ExecuteDeleteAsync</c> on the action's
/// <see cref="ActionContext.Db"/>, inside the action's transaction; their stock levels go with them through the
/// database's cascade.
/// </summary>
/// <remarks>
/// By design the body bypasses the delete pipeline: no delete hook and no <see cref="Operation.Delete"/> authorizer
/// runs. The bound collection is authorized and filtered for <see cref="Operation.Update"/>, as for every action, and
/// <see cref="ArchiveDiscontinuedAuthorizer"/> lets only signed-in callers run it.
/// </remarks>
public sealed class ArchiveDiscontinued : ICollectionAction<Product, NoArgs, int>
{
    /// <inheritdoc/>
    public async ValueTask<ApiResult<int>> InvokeAsync(IQueryable<Product> entities, NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => await entities.Where(p => p.Discontinued).ExecuteDeleteAsync(cancellationToken);
}

/// <summary>
/// Lets signed-in users only archive discontinued products, since <see cref="ArchiveDiscontinued"/> deletes without
/// the delete pipeline.
/// </summary>
public sealed class ArchiveDiscontinuedAuthorizer : IAuthorize<ArchiveDiscontinued>
{
    /// <inheritdoc/>
    public ValueTask<HookResult> Authorize(AuthorizeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.Identity?.IsAuthenticated == true
            ? HookResult.Continue
            : HookResult.Reject(ProblemKind.Forbidden, "Sign in to archive products.");
    }
}

/// <summary>
/// The arguments of <see cref="RestockAll"/>. The constructor refuses a quantity that is not positive; since the
/// generated operation table builds the record, OData answers that refusal <c>400</c> and GraphQL
/// <c>INVALID_ARGUMENT</c>, with its message.
/// </summary>
/// <param name="Quantity">How many items to add to every stock level; more than zero.</param>
public sealed record RestockArgs(int Quantity)
{
    /// <summary>
    /// Gets how many items to add to every stock level; more than zero.
    /// </summary>
    public int Quantity { get; } = Quantity > 0
        ? Quantity
        : throw new ArgumentOutOfRangeException(nameof(Quantity), "Quantity must be positive.");
}

/// <summary>
/// Adds the same quantity to every stock level of the products the caller sees, each through
/// <see cref="ActionContext.Api"/>, so that <see cref="StockLevelProductCheck"/> runs for each, and logs the restock
/// once the action has committed. An action without a result.
/// </summary>
/// <remarks>
/// Stock levels belong to no tenant, but <see cref="StockLevelProductCheck"/> refuses a write to the stock of a
/// product the caller cannot see, so the action reads the stock levels through the products the caller sees.
/// Stock levels are nested-only (<see cref="ShopContext.ConfigureApi"/>): clients reach them through
/// <see cref="Product.StockLevels"/> only and cannot write them, but the action is the host's own code, so its
/// <see cref="ActionContext.Api"/> may update them by key, through their hooks.
/// </remarks>
/// <param name="logger">The logger the restock goes to after the commit.</param>
public sealed partial class RestockAll(ILogger<RestockAll> logger) : IAction<RestockArgs, NoResult>
{
    /// <inheritdoc/>
    public async ValueTask<ApiResult<NoResult>> InvokeAsync(RestockArgs args, ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(context);
        var levels = await context.Api.Query<Product>().SelectMany(p => p.StockLevels).ToListAsync(cancellationToken);
        if (!levels.IsSuccess)
        {
            return levels.Problem!;
        }

        var quantity = args.Quantity;
        foreach (var level in levels.Value)
        {
            var restocked = level.Quantity + quantity;
            var updated = await context.Api.UpdateAsync<StockLevel>(
                new object[] { level.ProductId, level.Warehouse },
                c => c.Set(s => s.Quantity, restocked),
                cancellationToken: cancellationToken);
            if (!updated.IsSuccess)
            {
                return updated.Problem!;
            }
        }

        var count = levels.Value.Count;
        context.AfterCommit(_ =>
        {
            Restocked(logger, count, quantity);
            return ValueTask.CompletedTask;
        });
        return NoResult.Value;
    }

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Restocked {Count} stock levels by {Quantity}.")]
    private static partial void Restocked(ILogger logger, int count, int quantity);
}

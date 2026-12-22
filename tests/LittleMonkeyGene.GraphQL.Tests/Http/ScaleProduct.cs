using LittleMonkeyGene.Samples.Shop;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A test-host action bound to <see cref="Product"/>, an entity type without a concurrency token, that takes a
/// <see cref="float"/> parameter and returns the product it is bound to, unchanged: an entity result whose selection
/// is checked after the input is read.
/// </summary>
public sealed class ScaleProduct : IBoundAction<Product, ScaleProductArgs, Product>
{
    /// <inheritdoc/>
    public ValueTask<ApiResult<Product>> InvokeAsync(Product entity, ScaleProductArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<Product>>(entity);
}

using LittleMonkeyGene.Samples.Shop;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// A test-host action bound to <see cref="Supplier"/>, an entity type with a concurrency token, that takes a
/// <see cref="float"/> parameter and returns the supplier it is bound to, unchanged: its input has the key, the
/// parameter and the <c>concurrencyToken</c>.
/// </summary>
public sealed class RateSupplier : IBoundAction<Supplier, RateSupplierArgs, Supplier>
{
    /// <inheritdoc/>
    public ValueTask<ApiResult<Supplier>> InvokeAsync(Supplier entity, RateSupplierArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<Supplier>>(entity);
}

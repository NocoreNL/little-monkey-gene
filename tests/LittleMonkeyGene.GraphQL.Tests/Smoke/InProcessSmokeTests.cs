using LittleMonkeyGene.GraphQL.Tests.Http;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Smoke;

/// <summary>
/// The GraphQL smoke scenarios against the sample hosted in process, on the data <c>--seed</c> writes.
/// </summary>
public sealed class InProcessSmokeTests : SmokeScenarios, IAsyncLifetime
{
    private ShopFactory? _shop;
    private HttpClient? _client;

    /// <summary>
    /// Gets a value indicating whether the sample can be reached: always, in process.
    /// </summary>
    public static new bool Reachable => true;

    /// <summary>
    /// Gets a value indicating whether the data scenarios run: always, in process.
    /// </summary>
    public static new bool DataScenarios => true;

    /// <summary>
    /// Gets a value indicating whether the Native AOT scenario runs: never, in process.
    /// </summary>
    public static new bool AotScenario => false;

    protected override HttpClient Client => _client ?? throw new InvalidOperationException("Not initialized.");

    protected override bool DataQueriesSupported => true;

    public async ValueTask InitializeAsync()
    {
        _shop = await ShopFactory.StartAsync(bulkProducts: ShopSeed.SmokeBulkProducts);
        _client = _shop.Client(user: null, tenant: null);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_shop is not null)
        {
            await _shop.DisposeAsync();
        }
    }
}

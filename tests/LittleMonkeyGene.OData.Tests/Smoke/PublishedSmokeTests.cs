using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.OData.Tests.Smoke;

/// <summary>
/// The smoke scenarios against a published (trimmed or Native AOT) sample started on a database seeded with
/// <c>--seed</c>. Every scenario is skipped unless <c>ODATA_SMOKE_URL</c> names the running sample;
/// <c>ODATA_SMOKE_AOT=1</c> says it is a Native AOT binary, which cannot run EF queries, and swaps the data scenarios
/// for one that expects the refusal.
/// </summary>
public sealed class PublishedSmokeTests : SmokeScenarios, IDisposable
{
    private static readonly SmokeEnvironment Environment = SmokeEnvironment.Read("ODATA");

    private readonly HttpClient? _client = Environment.Reachable ? new HttpClient { BaseAddress = new Uri(Environment.Url!) } : null;

    /// <summary>
    /// Gets a value indicating whether <c>ODATA_SMOKE_URL</c> is set.
    /// </summary>
    public static new bool Reachable => Environment.Reachable;

    /// <summary>
    /// Gets a value indicating whether the data scenarios run: the sample is reachable and not Native AOT.
    /// </summary>
    public static new bool DataScenarios => Environment.DataScenarios;

    /// <summary>
    /// Gets a value indicating whether the Native AOT scenario runs: the sample is reachable and Native AOT.
    /// </summary>
    public static new bool AotScenario => Environment.AotScenario;

    protected override HttpClient Client => _client ?? throw new InvalidOperationException("ODATA_SMOKE_URL is not set.");

    protected override bool DataQueriesSupported => !Environment.Aot;

    public void Dispose() => _client?.Dispose();
}

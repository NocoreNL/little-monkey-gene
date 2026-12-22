using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Smoke;

/// <summary>
/// The GraphQL smoke scenarios against a published (trimmed or Native AOT) sample started on a database seeded with
/// <c>--seed</c>. Every scenario is skipped unless <c>GRAPHQL_SMOKE_URL</c> names the running sample;
/// <c>GRAPHQL_SMOKE_AOT=1</c> says it is a Native AOT binary, which cannot run EF queries, and reduces the scenarios to
/// introspection and one data query that must answer <c>INTERNAL</c>.
/// </summary>
public sealed class PublishedSmokeTests : SmokeScenarios, IDisposable
{
    private static readonly SmokeEnvironment Smoke = SmokeEnvironment.Read("GRAPHQL");

    private readonly HttpClient? _client = Smoke.Reachable ? new HttpClient { BaseAddress = new Uri(Smoke.Url!) } : null;

    /// <summary>
    /// Gets a value indicating whether <c>GRAPHQL_SMOKE_URL</c> is set.
    /// </summary>
    public static new bool Reachable => Smoke.Reachable;

    /// <summary>
    /// Gets a value indicating whether the data scenarios run: the sample is reachable and not Native AOT.
    /// </summary>
    public static new bool DataScenarios => Smoke.DataScenarios;

    /// <summary>
    /// Gets a value indicating whether the Native AOT scenario runs: the sample is reachable and Native AOT.
    /// </summary>
    public static new bool AotScenario => Smoke.AotScenario;

    protected override HttpClient Client => _client ?? throw new InvalidOperationException("GRAPHQL_SMOKE_URL is not set.");

    protected override bool DataQueriesSupported => !Smoke.Aot;

    public void Dispose() => _client?.Dispose();
}

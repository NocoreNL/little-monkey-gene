namespace LittleMonkeyGene.OData.Tests.Smoke;

/// <summary>
/// The smoke scenarios against a published (trimmed or Native AOT) sample started on a database seeded with
/// <c>--seed</c>. Every scenario is skipped unless <c>ODATA_SMOKE_URL</c> names the running sample;
/// <c>ODATA_SMOKE_AOT=1</c> says it is a Native AOT binary, which cannot run EF queries, and swaps the data scenarios
/// for one that expects the refusal.
/// </summary>
public sealed class PublishedSmokeTests : SmokeScenarios, IDisposable
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("ODATA_SMOKE_URL");
    private static readonly bool Aot = Environment.GetEnvironmentVariable("ODATA_SMOKE_AOT") == "1";

    private readonly HttpClient? _client = string.IsNullOrEmpty(Url) ? null : new HttpClient { BaseAddress = new Uri(Url) };

    /// <summary>
    /// Gets a value indicating whether <c>ODATA_SMOKE_URL</c> is set.
    /// </summary>
    public static new bool Reachable => !string.IsNullOrEmpty(Url);

    /// <summary>
    /// Gets a value indicating whether the data scenarios run: the sample is reachable and not Native AOT.
    /// </summary>
    public static new bool DataScenarios => Reachable && !Aot;

    /// <summary>
    /// Gets a value indicating whether the Native AOT scenario runs: the sample is reachable and Native AOT.
    /// </summary>
    public static new bool AotScenario => Reachable && Aot;

    protected override HttpClient Client => _client ?? throw new InvalidOperationException("ODATA_SMOKE_URL is not set.");

    protected override bool DataQueriesSupported => !Aot;

    public void Dispose() => _client?.Dispose();
}

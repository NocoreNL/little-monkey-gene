namespace LittleMonkeyGene.Testing.Hosting;

/// <summary>
/// What the published-sample smoke tests read from the environment: where the sample runs and whether it is a Native
/// AOT binary.
/// </summary>
/// <param name="Url">The sample's base address, or <see langword="null"/> or empty when none is running.</param>
/// <param name="Aot">Whether the sample is a Native AOT binary, which cannot run EF queries.</param>
public sealed record SmokeEnvironment(string? Url, bool Aot)
{
    /// <summary>
    /// Gets a value indicating whether a sample is running.
    /// </summary>
    public bool Reachable => !string.IsNullOrEmpty(Url);

    /// <summary>
    /// Gets a value indicating whether the data scenarios run: the sample is reachable and not Native AOT.
    /// </summary>
    public bool DataScenarios => Reachable && !Aot;

    /// <summary>
    /// Gets a value indicating whether the Native AOT scenario runs: the sample is reachable and Native AOT.
    /// </summary>
    public bool AotScenario => Reachable && Aot;

    /// <summary>
    /// Reads <c>{prefix}_SMOKE_URL</c> and <c>{prefix}_SMOKE_AOT</c> (<c>1</c> means Native AOT).
    /// </summary>
    /// <param name="prefix">The adapter's prefix, for example <c>ODATA</c>.</param>
    /// <returns>The environment the variables describe.</returns>
    public static SmokeEnvironment Read(string prefix)
        => new(
            Environment.GetEnvironmentVariable($"{prefix}_SMOKE_URL"),
            Environment.GetEnvironmentVariable($"{prefix}_SMOKE_AOT") == "1");
}

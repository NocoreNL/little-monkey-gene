using System.Runtime.CompilerServices;

namespace LittleMonkeyGene;

/// <summary>
/// The decision both adapters' options make: whether a limited nested collection is limited in the database, with
/// <c>APPLY</c> or <c>LATERAL</c>, or by the adapter afterwards. The settings stay on each adapter's options, per
/// endpoint or per schema; this is the one place that reads them.
/// </summary>
internal static class NestedCollectionPolicy
{
    /// <summary>
    /// Creates the default set of providers that translate a limited collection with a navigation below it: SQL Server
    /// and PostgreSQL, case-sensitive.
    /// </summary>
    /// <returns>A new, mutable set.</returns>
    internal static ISet<string> DefaultLateralJoinProviders()
        => new HashSet<string>(StringComparer.Ordinal)
        {
            "Microsoft.EntityFrameworkCore.SqlServer",
            "Npgsql.EntityFrameworkCore.PostgreSQL",
        };

    /// <summary>
    /// Refuses a set of providers that has a <see langword="null"/> or blank entry.
    /// </summary>
    /// <param name="providers">The providers an options type holds.</param>
    /// <param name="optionsName">The name of the options type, as the message names it.</param>
    /// <param name="paramName">The name the exception gives: the caller's expression for <paramref name="providers"/>.</param>
    /// <exception cref="ArgumentException">An entry is <see langword="null"/> or blank.</exception>
    internal static void ThrowIfBlank(
        ISet<string> providers,
        string optionsName,
        [CallerArgumentExpression(nameof(providers))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (providers.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException($"An entry of {optionsName}.LateralJoinProviders is null or blank; name each provider as DbContext.Database.ProviderName gives it.", paramName);
        }
    }

    /// <summary>
    /// Tells whether nested collections are limited in the database: as the option says where it is set, and otherwise
    /// exactly when the provider is one of the lateral-join providers; an unknown provider is not.
    /// </summary>
    /// <param name="option">The option, or <see langword="null"/> to decide by provider.</param>
    /// <param name="providers">The providers that translate such a collection.</param>
    /// <param name="providerName">The EF Core provider's name, or <see langword="null"/> when it is not known.</param>
    /// <returns><see langword="true"/> when the database limits them.</returns>
    internal static bool LimitsInDatabase(bool? option, ISet<string> providers, string? providerName)
    {
        ArgumentNullException.ThrowIfNull(providers);
        return option ?? (providerName is not null && providers.Contains(providerName));
    }

    /// <summary>
    /// Gives the arguments the adapters log with their decision.
    /// </summary>
    /// <param name="option">The option, or <see langword="null"/> when it is left to the provider.</param>
    /// <param name="providers">The providers that translate such a collection.</param>
    /// <param name="providerName">The EF Core provider's name, or <see langword="null"/> when it is not known.</param>
    /// <returns>The provider name or <c>unknown</c>, <c>is in</c> or <c>is not in</c>, and the option or <c>default</c>.</returns>
    internal static (string Provider, string Listed, string Option) Describe(bool? option, ISet<string> providers, string? providerName)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var listed = providerName is not null && providers.Contains(providerName);
        return (providerName ?? "unknown", listed ? "is in" : "is not in", option?.ToString() ?? "default");
    }
}

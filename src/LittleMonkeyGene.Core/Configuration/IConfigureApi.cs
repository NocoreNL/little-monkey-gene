using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Shapes the API surface of a database context: which entity sets are hidden, which are reachable only through
/// navigations, and which navigations are hidden. Every entity set the context declares is exposed unless this says
/// otherwise. The generated model calls <see cref="ConfigureApi"/> once, when the model is built. Implement it on the
/// context marked <see cref="ApiContextAttribute"/>, or on the API class that declares the context with
/// <see cref="ApiContextAttribute{TContext}"/>; only that one is called.
/// </summary>
/// <typeparam name="TContext">The database context whose API surface this shapes.</typeparam>
public interface IConfigureApi<TContext>
    where TContext : DbContext
{
    /// <summary>
    /// Declares the exclusions from the API surface.
    /// </summary>
    /// <param name="api">The configuration to declare them on.</param>
    static abstract void ConfigureApi(ApiConfiguration<TContext> api);
}

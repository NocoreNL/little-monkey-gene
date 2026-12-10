using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Shapes the API surface of a database context: which entity sets are hidden, which are reachable only through
/// navigations, and which navigations are hidden. Every entity set the context declares is exposed unless this says
/// otherwise. The generated model calls <see cref="ConfigureApi"/> once, when the model is built.
/// </summary>
/// <typeparam name="TContext">The database context itself.</typeparam>
public interface IConfigureApi<TContext>
    where TContext : DbContext
{
    /// <summary>
    /// Declares the exclusions from the API surface.
    /// </summary>
    /// <param name="api">The configuration to declare them on.</param>
    static abstract void ConfigureApi(ApiConfiguration<TContext> api);
}

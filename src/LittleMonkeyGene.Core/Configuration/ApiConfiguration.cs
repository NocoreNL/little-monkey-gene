using System.ComponentModel;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Runs a context's API configuration for generated code.
/// </summary>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ApiConfiguration
{
    /// <summary>
    /// Calls <see cref="IConfigureApi{TContext}.ConfigureApi"/> of <typeparamref name="TContext"/> with a configuration
    /// that records into <paramref name="record"/>. The call goes through the constraint, so an explicit
    /// implementation of the method is called too.
    /// </summary>
    /// <typeparam name="TContext">The database context.</typeparam>
    /// <param name="record">The record to fill.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Run<TContext>(ApiConfigurationRecord record)
        where TContext : DbContext, IConfigureApi<TContext>
        => TContext.ConfigureApi(new ApiConfiguration<TContext>(record));

    /// <summary>
    /// Calls <see cref="IConfigureApi{TContext}.ConfigureApi"/> of the API class <typeparamref name="TApi"/> with a
    /// configuration of <typeparamref name="TContext"/> that records into <paramref name="record"/>: the counterpart of
    /// <see cref="Run{TContext}"/> for a context declared with <see cref="ApiContextAttribute{TContext}"/> on an API
    /// class. The call goes through the constraint, so an explicit implementation of the method is called too.
    /// </summary>
    /// <typeparam name="TContext">The database context.</typeparam>
    /// <typeparam name="TApi">The API class that declares the context and implements its configuration.</typeparam>
    /// <param name="record">The record to fill.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Run<TContext, TApi>(ApiConfigurationRecord record)
        where TContext : DbContext
        where TApi : IConfigureApi<TContext>
        => TApi.ConfigureApi(new ApiConfiguration<TContext>(record));
}

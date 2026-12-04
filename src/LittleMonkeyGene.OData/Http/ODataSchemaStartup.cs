using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the schema of one context when the host starts, so that a descriptor table that does not match the EF Core
/// model stops the host instead of failing the first request.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="service">The service whose schema is built.</param>
internal sealed class ODataSchemaStartup<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataService<TContext> service)
    : IHostedService
    where TContext : DbContext
{
    /// <summary>
    /// Builds the schema.
    /// </summary>
    /// <param name="cancellationToken">Not used; the build does not wait on anything that can be cancelled.</param>
    /// <returns>A task that completes when the schema is built, or fails with the reason it cannot be.</returns>
    public Task StartAsync(CancellationToken cancellationToken) => service.GetSchemaAsync();

    /// <summary>
    /// Does nothing.
    /// </summary>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

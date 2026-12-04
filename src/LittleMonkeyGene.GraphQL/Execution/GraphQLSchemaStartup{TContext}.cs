using System.Diagnostics.CodeAnalysis;
using HotChocolate.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the schema model of one context when the host starts, and then Hot Chocolate's request executor for its
/// schema, so that a descriptor table that does not match the EF Core model, or a schema Hot Chocolate refuses, stops
/// the host instead of failing the first request.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="service">The service whose schema model is built.</param>
/// <param name="executors">Builds the request executor of the schema.</param>
internal sealed class GraphQLSchemaStartup<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(
    GraphQLService<TContext> service,
    IRequestExecutorProvider executors)
    : IHostedService
    where TContext : DbContext
{
    /// <summary>
    /// Builds the schema model, then the request executor.
    /// </summary>
    /// <param name="cancellationToken">Cancels the build of the request executor.</param>
    /// <returns>A task that completes when both are built, or fails with the reason they cannot be.</returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await service.GetSchemaAsync().ConfigureAwait(false);
        await executors.GetExecutorAsync(GraphQLService<TContext>.SchemaName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Does nothing.
    /// </summary>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

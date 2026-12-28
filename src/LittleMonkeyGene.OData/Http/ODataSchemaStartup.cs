using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the schemas of one context when the host starts, one per EDM namespace its endpoints announced, so that a
/// descriptor table that does not match the EF Core model stops the host instead of failing the first request. An
/// endpoint mapped after this has run, as a <c>Startup</c> class maps it in <c>Configure</c> while the web host starts,
/// builds its schema when it is mapped (<see cref="ODataService{TContext}.Announce"/>).
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="service">The service whose schemas are built.</param>
internal sealed class ODataSchemaStartup<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(ODataService<TContext> service)
    : IHostedService
    where TContext : DbContext
{
    /// <summary>
    /// Builds the schemas.
    /// </summary>
    /// <param name="cancellationToken">Not used; the build does not wait on anything that can be cancelled.</param>
    /// <returns>A task that completes when every schema is built, or fails with the reason one cannot be.</returns>
    public Task StartAsync(CancellationToken cancellationToken) => service.BuildAnnouncedAsync();

    /// <summary>
    /// Does nothing.
    /// </summary>
    /// <param name="cancellationToken">Not used.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

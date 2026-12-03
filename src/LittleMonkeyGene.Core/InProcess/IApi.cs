using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// The typed entry point for code in the same process: operations on the entities of <typeparamref name="TContext"/>
/// that run through the same hooks as the protocol adapters, with filters placed inside every lambda.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
public interface IApi<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>
    where TContext : DbContext
{
    /// <summary>
    /// Starts describing operations on behalf of a caller.
    /// </summary>
    /// <param name="user">The caller, which hook contexts carry as their user.</param>
    /// <returns>The caller, to which further values can be added.</returns>
    ApiCaller<TContext> For(ClaimsPrincipal user);
}

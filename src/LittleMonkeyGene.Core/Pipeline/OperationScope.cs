using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// What one call into the pipeline runs with: the request's services, the operation's own database context and the caller.
/// </summary>
/// <param name="Services">The service provider of the current request, from which hooks are resolved.</param>
/// <param name="DbContext">The database context of this operation.</param>
/// <param name="User">The caller.</param>
public sealed record OperationScope(IServiceProvider Services, DbContext DbContext, ClaimsPrincipal User);

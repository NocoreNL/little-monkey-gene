using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// What the registration of the GraphQL schema of <typeparamref name="TContext"/> was given.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="Options">The validated options.</param>
/// <param name="Sets">Gives the entity set descriptors.</param>
internal sealed record GraphQLRegistration<TContext>(GraphQLApiOptions Options, Func<IReadOnlyList<GraphQLEntitySet>> Sets)
    where TContext : DbContext;

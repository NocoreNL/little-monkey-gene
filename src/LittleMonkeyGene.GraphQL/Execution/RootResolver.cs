using HotChocolate.Resolvers;

namespace LittleMonkeyGene;

/// <summary>
/// Resolves a root field of the adapter, once <see cref="FieldResolution.Root"/> has counted it against the request's
/// root fields: the field's own checks, then its operation.
/// </summary>
/// <param name="context">The field's resolver context.</param>
/// <param name="state">The request's state.</param>
/// <returns>The field's value.</returns>
internal delegate Task<object?> RootResolver(IResolverContext context, GraphQLRequestState state);

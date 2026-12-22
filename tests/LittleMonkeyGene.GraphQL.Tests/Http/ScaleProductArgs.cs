namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The arguments of <see cref="ScaleProduct"/>: a <see cref="float"/>, the one parameter type whose values Hot
/// Chocolate takes (any <c>Float</c>) but the adapter can refuse by conversion alone (one too large for a
/// <see cref="float"/>).
/// </summary>
/// <param name="Factor">The factor.</param>
public sealed record ScaleProductArgs(float Factor);

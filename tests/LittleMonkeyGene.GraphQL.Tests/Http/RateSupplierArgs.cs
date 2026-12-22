namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The arguments of <see cref="RateSupplier"/>: a <see cref="float"/>, which the adapter refuses by conversion alone
/// when it is too large for a <see cref="float"/>.
/// </summary>
/// <param name="Rating">The rating.</param>
public sealed record RateSupplierArgs(float Rating);

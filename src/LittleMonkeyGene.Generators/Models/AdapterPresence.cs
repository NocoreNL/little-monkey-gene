namespace LittleMonkeyGene.Generators;

/// <summary>
/// Which adapter packages the compilation references. The Core generator emits an adapter's registration method only
/// when the adapter is there, or the method would name types the project cannot see.
/// </summary>
/// <param name="OData">Whether the compilation references the OData adapter.</param>
/// <param name="GraphQL">Whether the compilation references the GraphQL adapter.</param>
internal sealed record AdapterPresence(bool OData, bool GraphQL);

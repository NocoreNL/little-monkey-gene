namespace LittleMonkeyGene.Generators;

/// <summary>
/// One declaration of a context as the generator's merge sees it: strings and the model only, no symbols or
/// locations, so that the merge can count the declarations of each context and stay cached.
/// </summary>
/// <param name="ContextKey">The <see cref="ContextDeclarations.ContextKey"/> of the declared context.</param>
/// <param name="GeneratedNames">The <see cref="ContextDeclarations.GeneratedNames"/> of the declaration.</param>
/// <param name="DeclarationName">The fully qualified name of the type that carries the attribute.</param>
/// <param name="Model">The model of the context, or <see langword="null"/> for a declaration with a <see cref="ContextDeclarations.Fault"/>.</param>
internal sealed record Declared(
    string ContextKey,
    EquatableArray<string> GeneratedNames,
    string DeclarationName,
    ContextModel? Model);

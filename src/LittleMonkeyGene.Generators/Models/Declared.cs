namespace LittleMonkeyGene.Generators;

/// <summary>
/// One declaration of a context as the generator's merge sees it: strings and the model only, no symbols or
/// locations, so that the merge can count the declarations of each context and stay cached.
/// </summary>
/// <param name="ContextKey">The <see cref="ContextDeclarations.ContextKey"/> of the declared context.</param>
/// <param name="GeneratedNames">The <see cref="ContextDeclarations.GeneratedNames"/> of the declaration.</param>
/// <param name="NameTaken">Whether a type of the compilation takes one of the generated names (<see cref="ContextDeclarations.IsNameTaken"/>).</param>
/// <param name="Model">The model of the context, or <see langword="null"/> for a declaration with a <see cref="ContextDeclarations.Fault"/>.</param>
internal sealed record Declared(
    string ContextKey,
    EquatableArray<string> GeneratedNames,
    bool NameTaken,
    ContextModel? Model);

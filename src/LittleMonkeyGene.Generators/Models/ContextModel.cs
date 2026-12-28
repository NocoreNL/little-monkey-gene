namespace LittleMonkeyGene.Generators;

/// <summary>
/// A database context declared for API generation, read once: every output of the context is written from it.
/// </summary>
/// <param name="Namespace">The namespace of the generated code, or <see langword="null"/> for the global namespace: the context's namespace for <c>[ApiContext]</c> on the context, the API class's for <c>[ApiContext&lt;TContext&gt;]</c>.</param>
/// <param name="Name">The name generated classes and methods start with: the context class name, prefixed with the names of the types it is nested in (<c>Outer_ShopContext</c>).</param>
/// <param name="Type">The fully qualified name of the context.</param>
/// <param name="IsPublic">Whether the generated classes are public: the context and every type it is nested in are public, and in the API-class form so are the API class and the types it is nested in.</param>
/// <param name="Entities">The entities the context exposes, one per entity type, ordered by set name.</param>
/// <param name="ConfiguredBy">The fully qualified name of the type whose <c>ConfigureApi</c> the generated model calls, the context or the API class, or <see langword="null"/> when none is called.</param>
/// <param name="DeclaredBy">The fully qualified name of the API class that declares the context, or <see langword="null"/> for <c>[ApiContext]</c> on the context.</param>
internal sealed record ContextModel(
    string? Namespace,
    string Name,
    string Type,
    bool IsPublic,
    EquatableArray<EntityModel> Entities,
    string? ConfiguredBy,
    string? DeclaredBy);

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Why one declaration of a context gets no generated code, whatever the other declarations of the compilation.
/// <see cref="ContextDeclarations.Fault"/> tests them in the order they are declared and returns the first that applies.
/// </summary>
internal enum DeclarationFault
{
    /// <summary>
    /// The declaration gets generated code, unless another declaration takes its context or one of its names.
    /// </summary>
    None,

    /// <summary>
    /// The class carries both <c>[ApiContext]</c> and <c>[ApiContext&lt;T&gt;]</c>.
    /// </summary>
    BothForms,

    /// <summary>
    /// The type argument of <c>[ApiContext&lt;T&gt;]</c> does not resolve or is not a <c>DbContext</c>; the compiler reports
    /// CS0246 or CS0311.
    /// </summary>
    NoContext,

    /// <summary>
    /// <c>[ApiContext&lt;T&gt;]</c> is on a record class; an API class is a class.
    /// </summary>
    Record,

    /// <summary>
    /// <c>[ApiContext&lt;T&gt;]</c> is on a <c>DbContext</c>, which makes the namespace of the generated code ambiguous.
    /// </summary>
    IsDbContext,

    /// <summary>
    /// The declaration or its context, or a type either is nested in, has type parameters (LMG011).
    /// </summary>
    Generic,

    /// <summary>
    /// Generated code cannot name the declaration or its context: it, or a type it is nested in, is private, protected
    /// or file-local (LMG019).
    /// </summary>
    NotNameable,

    /// <summary>
    /// An API class names a context of another assembly that carries <c>[ApiContext]</c> there, so that assembly
    /// declares it already.
    /// </summary>
    DeclaredInReference,

    /// <summary>
    /// An API class names a context of another assembly that is not public, or is nested in a type that is not.
    /// </summary>
    ContextNotPublic,

    /// <summary>
    /// An API class names a context of another assembly one of whose exposed entity types is not public.
    /// </summary>
    EntityNotPublic,
}

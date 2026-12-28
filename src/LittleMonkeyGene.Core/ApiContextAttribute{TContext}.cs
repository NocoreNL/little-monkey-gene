using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Declares <typeparamref name="TContext"/> as a database context whose entity sets are exposed through the API and
/// for which hook wiring is generated, from a class of the API project, the "API class". Use it to declare the API
/// without touching the assembly of the context; <see cref="ApiContextAttribute"/> on the context itself is the other
/// form. A context is declared once, in one of the two forms.
/// </summary>
/// <typeparam name="TContext">The database context to declare.</typeparam>
/// <remarks>
/// <para>
/// <b>On the context.</b> <see cref="ApiContextAttribute"/> goes on the <see cref="DbContext"/> class. The context may
/// implement <see cref="IConfigureApi{TContext}"/> for itself to shape its API surface, and the generated classes
/// (<c>{Context}Api</c>, <c>Add{Context}Api</c>, …) go to the context's namespace.
/// </para>
/// <para>
/// <b>On an API class.</b> <c>[ApiContext&lt;TContext&gt;]</c> goes on a class, not a record, which may be
/// <see langword="static"/> and is never created; it only declares. It takes one context. The API class may implement
/// <see cref="IConfigureApi{TContext}"/> of <typeparamref name="TContext"/>, and then the context must not (LMG037).
/// The generated classes keep the names they have with <see cref="ApiContextAttribute"/> on the context
/// (<c>{Context}Api</c>, <c>Add{Context}Api</c>, …) and go to the API class's namespace. The context and the entity
/// types of its <see cref="DbSet{TEntity}"/> properties must be <see langword="public"/>. A non-public
/// <see cref="DbSet{TEntity}"/> property of a context in another assembly is not seen and not exposed, unless the
/// data assembly grants <c>InternalsVisibleTo</c> to the API assembly. This form needs C# 11 or later.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class ApiContextAttribute<TContext> : Attribute
    where TContext : DbContext;

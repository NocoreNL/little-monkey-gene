using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Marks a database context whose entity sets are exposed through the API and for which hook wiring is generated.
/// Put it on the context itself; to declare the API without touching the assembly of the context, use
/// <see cref="ApiContextAttribute{TContext}"/> on a class of your own instead. A context is declared once, in one of
/// the two forms.
/// </summary>
/// <remarks>
/// <para>
/// <b>On the context.</b> <c>[ApiContext]</c> goes on the <see cref="DbContext"/> class. The context may implement
/// <see cref="IConfigureApi{TContext}"/> for itself to shape its API surface, and the generated classes
/// (<c>{Context}Api</c>, <c>Add{Context}Api</c>, …) go to the context's namespace.
/// </para>
/// <para>
/// <b>On an API class.</b> <see cref="ApiContextAttribute{TContext}"/> goes on a class of the API project and names
/// the context as its type argument, so the assembly of the context need not reference this library. The generated
/// classes keep the same names and go to the API class's namespace; the API class may implement
/// <see cref="IConfigureApi{TContext}"/> instead of the context. It needs C# 11 or later.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ApiContextAttribute : Attribute;

using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the hooks of one operation. Every hook class is resolved from the request's services as itself.
/// </summary>
/// <typeparam name="TOperation">The operation class.</typeparam>
/// <remarks>
/// For code the source generator writes; not a supported API, and it can change in any release. The generator
/// ships with the library, so the code it writes always matches this version.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class OperationBuilder<TOperation>
    where TOperation : class
{
    private readonly OperationBinding<TOperation> _binding;

    internal OperationBuilder(OperationBinding<TOperation> binding) => _binding = binding;

    /// <summary>
    /// Registers an authorizer for the operation, which decides whether the caller may invoke it at all.
    /// </summary>
    /// <typeparam name="THook">The hook class.</typeparam>
    /// <returns>This builder.</returns>
    public OperationBuilder<TOperation> Authorize<THook>()
        where THook : class, IAuthorize<TOperation>
    {
        _binding.Authorizers.Add(static services => services.GetRequiredService<THook>().Authorize);
        return this;
    }

    /// <summary>
    /// Marks the operation's result type as checked by the LittleMonkeyGene generator (analyzer LMG023), so Core skips
    /// its own scan of nested member and element types. Generated registrations call this; hand-written registrations
    /// should not.
    /// </summary>
    /// <returns>This builder.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public OperationBuilder<TOperation> ResultCheckedAtCompileTime()
    {
        _binding.ResultCheckedAtCompileTime = true;
        return this;
    }
}

using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene;

/// <summary>
/// Registers the hooks of one operation. Every hook class is resolved from the request's services as itself.
/// </summary>
/// <typeparam name="TOperation">The operation class.</typeparam>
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
        _binding.Authorizers.Add(static services => services.GetRequiredService<THook>());
        return this;
    }
}

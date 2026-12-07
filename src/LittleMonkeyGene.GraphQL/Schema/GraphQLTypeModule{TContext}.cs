using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types.Descriptors;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Gives Hot Chocolate the types of the schema of one context, built by <see cref="GraphQLTypeFactory"/>,
/// <see cref="MutationTypeFactory"/> and <see cref="OperationTypeFactory"/> from the context's schema model.
/// </summary>
/// <typeparam name="TContext">The database context whose entities the API exposes.</typeparam>
/// <param name="service">The adapter's service, which gives the schema model.</param>
internal sealed class GraphQLTypeModule<[DynamicallyAccessedMembers(Trimming.ContextMembers)] TContext>(GraphQLService<TContext> service)
    : ITypeModule
    where TContext : DbContext
{
    /// <summary>
    /// Never raised: the schema model does not change after the host starts.
    /// </summary>
    public event EventHandler<EventArgs>? TypesChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Creates the types from the schema model, which is built at the host's start.
    /// </summary>
    /// <param name="context">Hot Chocolate's descriptor context; not used.</param>
    /// <param name="cancellationToken">Not used; the schema model is built once.</param>
    /// <returns>The types.</returns>
    public async ValueTask<IReadOnlyCollection<ITypeSystemMember>> CreateTypesAsync(
        IDescriptorContext context,
        CancellationToken cancellationToken)
    {
        var schema = await service.GetSchemaAsync().ConfigureAwait(false);
        return
        [
            .. GraphQLTypeFactory.Create(schema, service.Logger),
            .. MutationTypeFactory.Create(schema, service.Logger),
            .. OperationTypeFactory.Create(schema, service.Logger),
        ];
    }
}

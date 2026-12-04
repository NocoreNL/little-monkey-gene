using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.Execution.Configuration;
using HotChocolate.Resolvers;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene;

/// <summary>
/// Gives Hot Chocolate the types of the schema of one context, from its schema model: an object type per entity type
/// with its scalar fields, an enum type per CLR enum, and a <c>Query</c> type with a root list field per entity set
/// whose type is the set's connection (<c>products: ProductsConnection</c>), nullable so that a root field
/// that fails does not null its siblings.
/// </summary>
/// <remarks>
/// The root list fields are not served yet: they check the request's caller, so a caller value the host refuses is
/// reported, and then fail with <c>INTERNAL</c>. Reading, navigations, arguments and paging are added on top of this.
/// </remarks>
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
        var types = new List<ITypeSystemMember>();
        foreach (var model in schema.Enums)
        {
            types.Add(EnumType.CreateUnsafe(Enum(model)));
        }

        var query = new ObjectTypeConfiguration("Query");
        foreach (var entity in schema.Entities)
        {
            types.Add(ObjectType.CreateUnsafe(Entity(entity)));
            types.Add(ObjectType.CreateUnsafe(Connection(entity)));

            // Nullable, so that a root field that fails is null on its own instead of nulling every other root field.
            query.Fields.Add(new ObjectFieldConfiguration(
                entity.ListField,
                $"The {entity.Set.Name} the caller may see.",
                TypeReference.Parse(ConnectionName(entity)),
                resolver: NotServedYet));
        }

        types.Add(ObjectType.CreateUnsafe(query));
        return types;
    }

    /// <summary>
    /// Gives the name of the connection type of an entity set, the set's name followed by <c>Connection</c>.
    /// </summary>
    /// <param name="entity">The entity type.</param>
    /// <returns>The type name, such as <c>ProductsConnection</c>.</returns>
    internal static string ConnectionName(GraphQLSchemaModel.Entity entity) => entity.Set.Name + "Connection";

    private static ObjectTypeConfiguration Entity(GraphQLSchemaModel.Entity entity)
    {
        var type = new ObjectTypeConfiguration(entity.TypeName, runtimeType: entity.ClrType);
        foreach (var scalar in entity.Scalars)
        {
            var read = entity.Set.Reader(scalar.Name);
            type.Fields.Add(new ObjectFieldConfiguration(
                scalar.FieldName,
                type: TypeReference.Parse(scalar.IsNullable ? scalar.TypeName : scalar.TypeName + "!"),
                pureResolver: ctx => read(ctx.Parent<object>())));
        }

        return type;
    }

    private static ObjectTypeConfiguration Connection(GraphQLSchemaModel.Entity entity)
    {
        var type = new ObjectTypeConfiguration(ConnectionName(entity), $"A page of {entity.Set.Name}.");
        type.Fields.Add(new ObjectFieldConfiguration(
            "nodes",
            "The entities of the page.",
            TypeReference.Parse($"[{entity.TypeName}!]!"),
            pureResolver: static ctx => ctx.Parent<IReadOnlyList<object>>()));
        return type;
    }

    private static EnumTypeConfiguration Enum(GraphQLSchemaModel.EnumModel model)
    {
        var type = new EnumTypeConfiguration(model.Name, runtimeType: model.ClrType);
        foreach (var (name, clrName) in model.Values)
        {
            type.Values.Add(new EnumValueConfiguration(name, runtimeValue: System.Enum.Parse(model.ClrType, clrName)));
        }

        return type;
    }

    private static ValueTask<object?> NotServedYet(IResolverContext context)
    {
        // Reports a caller value the host refused, as every field that needs the caller will.
        _ = GraphQLRequestState.Get(context).Caller;
        throw new GraphQLException(ErrorBuilder.New()
            .SetMessage($"The field '{context.Selection.Field.Name}' is not served yet.")
            .SetCode(GraphQLErrorCodes.Internal)
            .Build());
    }
}

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LittleMonkeyGene.Testing;

/// <summary>Configures the concurrency token a database server generates, for the test models that need one.</summary>
public static class DatabaseTokens
{
    /// <summary>
    /// Gives an entity type the shadow concurrency token its provider generates: on SQL Server a <c>rowversion</c>
    /// column <c>RowVersion</c>, on PostgreSQL the system column <c>xmin</c>; on SQLite, which generates none, nothing.
    /// </summary>
    /// <remarks>
    /// EF caches the model once per context type, so a model that calls this has the shape of the first provider it
    /// meets in the process: a test run uses one provider throughout (<c>LMG_TEST_PROVIDER</c>), which makes the
    /// provider-specific shape safe without a custom model cache key.
    /// </remarks>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="entity">The entity type's builder.</param>
    /// <param name="providerName">The context's provider, <see cref="Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade.ProviderName"/>.</param>
    public static void Configure<T>(EntityTypeBuilder<T> entity, string? providerName)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        switch (providerName)
        {
            case "Microsoft.EntityFrameworkCore.SqlServer":
                entity.Property<byte[]>("RowVersion").IsRowVersion();
                break;
            case "Npgsql.EntityFrameworkCore.PostgreSQL":
                entity.Property<uint>("xmin").HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
                break;
            default:
                break;
        }
    }
}

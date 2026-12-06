using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace LittleMonkeyGene.Testing;

/// <summary>
/// Gives every integer key on SQL Server a sequence default instead of IDENTITY, so that seeds can insert explicit key values without
/// IDENTITY_INSERT.
/// </summary>
/// <param name="dependencies">The model customizer dependencies.</param>
public sealed class KeySequenceModelCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    /// <inheritdoc/>
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        SqlServerModelBuilderExtensions.UseKeySequences(modelBuilder);
    }
}

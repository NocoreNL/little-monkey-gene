using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene.Testing;

/// <summary>
/// Builds the EF Core model of a test context; the SQLite connection is never opened.
/// </summary>
public static class ModelOf
{
    /// <summary>
    /// Builds the model of <typeparamref name="TContext"/> without reaching a database.
    /// </summary>
    /// <typeparam name="TContext">The context type, which has a constructor taking its options.</typeparam>
    /// <returns>The EF Core model.</returns>
    public static IModel Build<TContext>()
        where TContext : DbContext
    {
        // Model only: no query reaches the database, so the provider does not matter.
        var options = new DbContextOptionsBuilder<TContext>().UseSqlite("Data Source=:memory:").Options;
        using var context = (TContext)Activator.CreateInstance(typeof(TContext), options)!;
        return context.Model;
    }
}

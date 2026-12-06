using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene.GraphQL.Tests.Models;

/// <summary>
/// Builds the EF Core model of a test context; the SQLite connection is never opened.
/// </summary>
internal static class ModelOf
{
    internal static IModel Build<TContext>()
        where TContext : DbContext
    {
        // Model only: no query reaches the database, so the provider does not matter.
        var options = new DbContextOptionsBuilder<TContext>().UseSqlite("Data Source=:memory:").Options;
        using var context = (TContext)Activator.CreateInstance(typeof(TContext), options)!;
        return context.Model;
    }
}

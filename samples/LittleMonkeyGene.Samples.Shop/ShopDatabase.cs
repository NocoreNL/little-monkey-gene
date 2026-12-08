using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Samples.Shop;

/// <summary>
/// Creates the sample's database: the tables of <see cref="ShopContext"/> through <c>EnsureCreated</c>, and the
/// <c>SupplierList</c> view that <see cref="SupplierSource"/> reads, which the model does not know about. Used by
/// <c>--seed</c> and the tests, on SQLite, SQL Server and PostgreSQL.
/// </summary>
/// <remarks>
/// <c>EnsureCreated</c> builds the design-time model, which Native AOT cannot, so these methods pass EF Core's
/// requirement on to their callers: only a JIT build creates the database, and a published binary is started on a file
/// <c>--seed</c> wrote.
/// </remarks>
public static class ShopDatabase
{
    private const string NeedsDynamicCode = "EnsureCreated builds the design-time model, which Native AOT cannot; create the database from a JIT build.";

    /// <summary>
    /// Creates the database with its tables and the <c>SupplierList</c> view, unless it exists.
    /// </summary>
    /// <param name="context">A context on the database.</param>
    /// <param name="cancellationToken">Cancels the creation.</param>
    /// <returns><see langword="true"/> when the database was created; <see langword="false"/> when it existed.</returns>
    [RequiresDynamicCode(NeedsDynamicCode)]
    public static async Task<bool> EnsureCreatedAsync(ShopContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Before the tables, so that a provider without a view statement here fails before anything is created.
        var view = CreateSupplierList(context);
        if (!await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await context.Database.ExecuteSqlRawAsync(view, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Creates the database with its tables and the <c>SupplierList</c> view, unless it exists.
    /// </summary>
    /// <param name="context">A context on the database.</param>
    /// <returns><see langword="true"/> when the database was created; <see langword="false"/> when it existed.</returns>
    [RequiresDynamicCode(NeedsDynamicCode)]
    public static bool EnsureCreated(ShopContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Before the tables, so that a provider without a view statement here fails before anything is created.
        var view = CreateSupplierList(context);
        if (!context.Database.EnsureCreated())
        {
            return false;
        }

        context.Database.ExecuteSqlRaw(view);
        return true;
    }

    /// <summary>
    /// Gives the <c>CREATE VIEW</c> of <c>SupplierList</c> in the syntax of the context's provider. The view selects
    /// every column of <c>Suppliers</c>, <c>TenantId</c> and the shadow version included, and every row: the filters
    /// restrict what a caller reads, never the view.
    /// </summary>
    /// <param name="context">A context on the database.</param>
    /// <returns>The statement.</returns>
    /// <exception cref="NotSupportedException">The provider is not one the sample is run on.</exception>
    private static string CreateSupplierList(ShopContext context) => context.Database.ProviderName switch
    {
        // On SQL Server and PostgreSQL, SELECT * is expanded when the view is created, so a later column change needs the view recreated; SQLite expands it on use.
        "Microsoft.EntityFrameworkCore.Sqlite" => """CREATE VIEW "SupplierList" AS SELECT * FROM "Suppliers";""",
        "Microsoft.EntityFrameworkCore.SqlServer" => "CREATE VIEW [SupplierList] AS SELECT * FROM [Suppliers];",
        "Npgsql.EntityFrameworkCore.PostgreSQL" => """CREATE VIEW "SupplierList" AS SELECT * FROM "Suppliers";""",
        var other => throw new NotSupportedException($"The sample creates its SupplierList view on SQLite, SQL Server and PostgreSQL, not on {other}."),
    };
}

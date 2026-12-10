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
    /// Creates the database with its tables, unless it exists, and the <c>SupplierList</c> view, which may exist: an
    /// existing database that lacks the view, because creating it failed once, gets it now, and two instances starting
    /// at once both succeed.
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
        var created = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await context.Database.ExecuteSqlRawAsync(view, cancellationToken).ConfigureAwait(false);
        return created;
    }

    /// <summary>
    /// Creates the database with its tables, unless it exists, and the <c>SupplierList</c> view, which may exist: an
    /// existing database that lacks the view, because creating it failed once, gets it now, and two instances starting
    /// at once both succeed.
    /// </summary>
    /// <param name="context">A context on the database.</param>
    /// <returns><see langword="true"/> when the database was created; <see langword="false"/> when it existed.</returns>
    [RequiresDynamicCode(NeedsDynamicCode)]
    public static bool EnsureCreated(ShopContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Before the tables, so that a provider without a view statement here fails before anything is created.
        var view = CreateSupplierList(context);
        var created = context.Database.EnsureCreated();
        context.Database.ExecuteSqlRaw(view);
        return created;
    }

    /// <summary>
    /// Gives the statement that creates the <c>SupplierList</c> view, or redefines an existing one, in the syntax of the
    /// context's provider. The view selects every column of <c>Suppliers</c>, <c>TenantId</c> and the shadow version
    /// included, and every row: the filters restrict what a caller reads, never the view.
    /// </summary>
    /// <param name="context">A context on the database.</param>
    /// <returns>The statement.</returns>
    /// <exception cref="NotSupportedException">The provider is not one the sample is run on.</exception>
    private static string CreateSupplierList(ShopContext context) => context.Database.ProviderName switch
    {
        // On SQL Server and PostgreSQL, SELECT * is expanded when the view is created, so a later column change needs the view recreated; SQLite expands it on use.
        // Each statement creates the view or redefines an existing one, without a separate existence check two starting instances could both pass. Neither
        // CREATE OR ALTER VIEW nor CREATE OR REPLACE VIEW keeps two concurrent creations apart (the loser fails with 2714 or on the catalog's unique index),
        // so a lock held to the end of the transaction serializes them: an application lock on SQL Server, whose CREATE OR ALTER VIEW must start its batch
        // and so runs through EXEC, and an advisory lock on PostgreSQL. CREATE OR REPLACE VIEW fails, rightly, when a table of that name exists.
        "Microsoft.EntityFrameworkCore.Sqlite" => """CREATE VIEW IF NOT EXISTS "SupplierList" AS SELECT * FROM "Suppliers";""",
        "Microsoft.EntityFrameworkCore.SqlServer" => "SET XACT_ABORT ON; BEGIN TRANSACTION; EXEC sp_getapplock @Resource = N'SupplierList', @LockMode = N'Exclusive'; EXEC(N'CREATE OR ALTER VIEW [SupplierList] AS SELECT * FROM [Suppliers];'); COMMIT;",
        "Npgsql.EntityFrameworkCore.PostgreSQL" => """DO $$ BEGIN PERFORM pg_advisory_xact_lock(hashtext('SupplierList')); CREATE OR REPLACE VIEW "SupplierList" AS SELECT * FROM "Suppliers"; END $$;""",
        var other => throw new NotSupportedException($"The sample creates its SupplierList view on SQLite, SQL Server and PostgreSQL, not on {other}."),
    };
}

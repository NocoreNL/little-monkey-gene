using LittleMonkeyGene.Testing;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Shop;

/// <summary>
/// A seeded shop database on the provider the test run selects that lives as long as this object, its contexts sharing one connection.
/// </summary>
public sealed class ShopDb : IDisposable
{
    private readonly Action<string>? _log;

    private ShopDb(Action<string>? log)
    {
        _log = log;
        Database = TestDatabase.Create();
    }

    public TestDatabase Database { get; }

    public static ShopDb CreateSeeded(Action<string>? log = null)
    {
        var db = new ShopDb(log);
        using var context = db.NewContext(logged: false);
        context.Database.EnsureCreated();
        var tools = new Category { Name = "Tools" };
        tools.Products.Add(new Product { Name = "Hammer", TenantId = 1, Price = 10 });
        tools.Products.Add(new Product { Name = "Saw", TenantId = 1, Price = 20, Discontinued = true });
        tools.Products.Add(new Product { Name = "Drill", TenantId = 2, Price = 30 });
        context.Categories.Add(tools);
        context.SaveChanges();
        db.Database.ResetKeySequences(context);
        return db;
    }

    public ShopContext NewContext(bool logged = true, bool retrying = false, bool orderedRowLimits = false, Func<DbContextOptions<ShopContext>, ShopContext>? create = null)
    {
        var options = Database.Use(
            new DbContextOptionsBuilder<ShopContext>(),
            sharedConnection: true,
            executionStrategy: retrying ? dependencies => new RetryOnTransientTestException(dependencies) : null);
        if (logged && _log is not null)
        {
            options.LogTo(_log, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]);
        }

        if (orderedRowLimits)
        {
            // A row limit without an ordering reads rows in no defined order: here it fails the test instead of warning.
            options.ConfigureWarnings(w => w.Throw(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.RowLimitingOperationWithoutOrderByWarning));
        }

        return create is null ? new ShopContext(options.Options) : create(options.Options);
    }

    public void Dispose() => Database.Dispose();
}

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests.Shop;

/// <summary>
/// A seeded SQLite in-memory shop database that lives as long as this object.
/// </summary>
public sealed class ShopDb : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly Action<string>? _log;

    private ShopDb(Action<string>? log)
    {
        _log = log;
        _connection.Open();
    }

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
        return db;
    }

    public ShopContext NewContext(bool logged = true, bool retrying = false)
    {
        var options = new DbContextOptionsBuilder<ShopContext>().UseSqlite(
            _connection,
            sqlite =>
            {
                if (retrying)
                {
                    sqlite.ExecutionStrategy(dependencies => new RetryOnTransientTestException(dependencies));
                }
            });
        if (logged && _log is not null)
        {
            options.LogTo(_log, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]);
        }

        return new ShopContext(options.Options);
    }

    public void Dispose() => _connection.Dispose();
}

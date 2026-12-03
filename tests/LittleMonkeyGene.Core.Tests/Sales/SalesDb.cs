using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace LittleMonkeyGene.Core.Tests.Sales;

/// <summary>
/// A seeded, shared-cache SQLite in-memory sales database. One connection keeps it alive for as long as this
/// object lives, so that parallel contexts can each open a connection of their own.
/// </summary>
public sealed class SalesDb : IDisposable
{
    private readonly SqliteConnection _keepAlive;

    private SalesDb()
    {
        ConnectionString = $"DataSource=sales-{Guid.NewGuid()};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(ConnectionString);
        _keepAlive.Open();
    }

    public string ConnectionString { get; }

    public static SalesDb CreateSeeded()
    {
        var db = new SalesDb();
        using var context = db.NewContext();
        context.Database.EnsureCreated();

        var ann = new Customer { Id = 1, Name = "Ann", Age = 30, TenantId = 1, Address = new Address { Id = 1, City = "Amsterdam", TenantId = 1 } };
        var bob = new Customer { Id = 2, Name = "Bob", Age = 40, TenantId = 2, Address = new Address { Id = 2, City = "Berlin", TenantId = 2 } };
        var cid = new Customer { Id = 3, Name = "Cid", Age = 50, TenantId = 1, Address = new Address { Id = 3, City = "Berlin", TenantId = 2 } };
        context.Customers.AddRange(ann, bob, cid);
        context.Orders.AddRange(
            new Order
            {
                Id = 1,
                Customer = ann,
                Status = OrderStatus.Open,
                Lines = [new OrderLine { Id = 1, ProductName = "Hammer", Quantity = 1, TenantId = 1 }],
            },
            new Order
            {
                Id = 2,
                Customer = bob,
                Status = OrderStatus.Open,
                Lines = [new OrderLine { Id = 2, ProductName = "Drill", Quantity = 5, TenantId = 2 }],
            },
            new Order
            {
                Id = 3,
                Customer = cid,
                Status = OrderStatus.Closed,
                Lines =
                [
                    new OrderLine { Id = 3, ProductName = "Saw", Quantity = 2, TenantId = 1 },
                    new OrderLine { Id = 4, ProductName = "Secret", Quantity = 1, TenantId = 2 },
                ],
            },
            new Order { Id = 4, Status = OrderStatus.Open });
        context.SaveChanges();
        return db;
    }

    public SalesContext NewContext(Action<string>? log = null)
    {
        var options = new DbContextOptionsBuilder<SalesContext>().UseSqlite(ConnectionString);
        if (log is not null)
        {
            options.LogTo(log, [RelationalEventId.CommandExecuted]);
        }

        return new SalesContext(options.Options);
    }

    public void Dispose() => _keepAlive.Dispose();
}

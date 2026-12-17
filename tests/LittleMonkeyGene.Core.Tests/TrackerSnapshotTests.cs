using LittleMonkeyGene.Core.Tests.Shop;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Pins what restoring a <see cref="TrackerSnapshot"/> does to the change tracker.
/// </summary>
public sealed class TrackerSnapshotTests : IDisposable
{
    private readonly ShopDb _shop = ShopDb.CreateSeeded();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _shop.Dispose();

    [Fact]
    public async Task Restore_detaches_what_was_added_after_the_snapshot()
    {
        await using var context = _shop.NewContext();
        var snapshot = TrackerSnapshot.Take(context);
        var added = new Product { Name = "Pliers", TenantId = 1, Price = 5, CategoryId = 1 };
        context.Products.Add(added);

        snapshot.Restore();

        context.ChangeTracker.Entries().Select(e => e.Entity).Should().NotContain(added);
    }

    [Fact]
    public async Task Restore_puts_changed_current_and_original_values_back_and_marks_the_entry_unchanged()
    {
        await using var context = _shop.NewContext();
        var hammer = await context.Products.SingleAsync(p => p.Name == "Hammer", Ct);
        var snapshot = TrackerSnapshot.Take(context);
        hammer.Price = 99;
        context.Entry(hammer).Property(p => p.Price).OriginalValue = 77;

        snapshot.Restore();

        hammer.Price.Should().Be(10);
        context.Entry(hammer).Property(p => p.Price).OriginalValue.Should().Be(10);
        context.Entry(hammer).State.Should().Be(EntityState.Unchanged);
    }

    [Fact]
    public async Task Restore_brings_back_an_entry_deleted_after_the_snapshot()
    {
        await using var context = _shop.NewContext();
        var hammer = await context.Products.SingleAsync(p => p.Name == "Hammer", Ct);
        var snapshot = TrackerSnapshot.Take(context);
        context.Products.Remove(hammer);

        snapshot.Restore();

        context.Entry(hammer).State.Should().Be(EntityState.Unchanged);
    }
}

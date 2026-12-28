using LittleMonkeyGene.Testing.Models;
using Microsoft.EntityFrameworkCore;

#pragma warning disable SA1403 // The two contexts share a name and differ only by namespace, which is the point.
namespace LittleMonkeyGene.GraphQL.Tests.Models.First
{
    /// <summary>
    /// A context named like <see cref="Second.Db"/>, in another namespace, that exposes widgets.
    /// </summary>
    public sealed class Db(DbContextOptions<Db> options) : DbContext(options)
    {
        public DbSet<Widget> Widgets => Set<Widget>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Widget>().HasKey(w => w.Code);
    }
}

namespace LittleMonkeyGene.GraphQL.Tests.Models.Second
{
    /// <summary>
    /// A gadget, the entity of <see cref="Db"/>.
    /// </summary>
    public sealed class Gadget
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    /// <summary>
    /// A context named like <see cref="First.Db"/>, in another namespace, that exposes gadgets.
    /// </summary>
    public sealed class Db(DbContextOptions<Db> options) : DbContext(options)
    {
        public DbSet<Gadget> Gadgets => Set<Gadget>();
    }
}
#pragma warning restore SA1403

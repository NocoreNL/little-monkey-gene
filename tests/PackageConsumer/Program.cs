using LittleMonkeyGene;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PackageConsumer;

var services = new ServiceCollection();
services.AddDbContext<ConsumerContext>(options => options.UseSqlite("DataSource=:memory:"));
services.AddConsumerContextApi();
using var provider = services.BuildServiceProvider();
provider.ValidateConsumerContextApi();
Console.WriteLine("package ok");

namespace PackageConsumer
{
    public class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    [ApiContext]
    public partial class ConsumerContext(DbContextOptions<ConsumerContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();
    }
}

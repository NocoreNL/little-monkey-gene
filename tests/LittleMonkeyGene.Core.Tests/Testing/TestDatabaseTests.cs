using System.Data.Common;
using System.Globalization;
using LittleMonkeyGene.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace LittleMonkeyGene.Core.Tests.Testing;

public sealed class TestDatabaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Server_commands_on_sql_server_trust_the_certificate_as_the_database_does()
    {
        var built = new SqlConnectionStringBuilder(
            TestDatabase.ServerConnectionString(TestProvider.SqlServer, "Server=db.example;User Id=sa;Password=x;Encrypt=True"));
        var postgres = "Host=db.example;Username=postgres;Password=x";

        built.TrustServerCertificate.Should().BeTrue();
        built.DataSource.Should().Be("db.example");
        built.Encrypt.Should().Be(SqlConnectionEncryptOption.Mandatory);
        TestDatabase.ServerConnectionString(TestProvider.PostgreSql, postgres).Should().Be(postgres);
    }

    [Fact]
    public async Task Fresh_database_is_empty()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);
        await using var context = NewContext(database);
        await context.Database.EnsureCreatedAsync(Ct);

        (await context.Items.CountAsync(Ct)).Should().Be(0);
    }

    [Fact]
    public async Task Parallel_fixtures_with_the_same_keys_are_isolated()
    {
        var databases = await Task.WhenAll(TestDatabase.CreateAsync(Ct), TestDatabase.CreateAsync(Ct));
        try
        {
            await Task.WhenAll(databases.Select(SeedOneAsync));

            foreach (var database in databases)
            {
                await using var context = NewContext(database);
                (await context.Items.CountAsync(Ct)).Should().Be(1);
            }
        }
        finally
        {
            foreach (var database in databases)
            {
                await database.DisposeAsync();
            }
        }

        static async Task SeedOneAsync(TestDatabase database)
        {
            await using var context = NewContext(database);
            await context.Database.EnsureCreatedAsync(Ct);
            context.Items.Add(new Item { Id = 1, Name = "one" });
            await context.SaveChangesAsync(Ct);
        }
    }

    [Fact]
    public async Task Insert_after_explicit_seed_gets_the_next_key()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);
        await using (var seed = NewContext(database))
        {
            await seed.Database.EnsureCreatedAsync(Ct);
            seed.Items.AddRange(new Item { Id = 1, Name = "a" }, new Item { Id = 2, Name = "b" }, new Item { Id = 7, Name = "g" });
            await seed.SaveChangesAsync(Ct);
            await database.ResetKeySequencesAsync(seed, Ct);
        }

        await using var context = NewContext(database);
        var item = new Item { Name = "next" };
        context.Items.Add(item);
        await context.SaveChangesAsync(Ct);

        item.Id.Should().Be(8);
    }

    [Fact]
    public async Task Shared_connection_mode_shares_one_transaction()
    {
        await using var database = await TestDatabase.CreateAsync(Ct);
        await using var first = NewContext(database, sharedConnection: true);
        await using var second = NewContext(database, sharedConnection: true);
        await first.Database.EnsureCreatedAsync(Ct);

        await using (var transaction = await first.Database.BeginTransactionAsync(Ct))
        {
            await second.Database.UseTransactionAsync(transaction.GetDbTransaction(), Ct);
            second.Items.Add(new Item { Id = 1, Name = "rolled back" });
            await second.SaveChangesAsync(Ct);
            await transaction.RollbackAsync(Ct);
        }

        await using var check = NewContext(database);
        (await check.Items.CountAsync(Ct)).Should().Be(0);
    }

    [Fact(Skip = SkipReasons.DropsServerDatabase, SkipUnless = nameof(TestProviders.IsServer), SkipType = typeof(TestProviders))]
    public async Task Drop_succeeds_with_an_open_connection()
    {
        var database = await TestDatabase.CreateAsync(Ct);
        var name = database.Connection.Database;
        await using var extra = NewConnection(database.Provider, database.ConnectionString);
        await extra.OpenAsync(Ct);

        await database.DisposeAsync();

        (await DatabaseExistsAsync(database, name)).Should().BeFalse();
    }

    private static DbConnection NewConnection(TestProvider provider, string connectionString) =>
        provider == TestProvider.SqlServer ? new SqlConnection(connectionString) : new NpgsqlConnection(connectionString);

    private static async Task<bool> DatabaseExistsAsync(TestDatabase database, string name)
    {
        var sqlServer = database.Provider == TestProvider.SqlServer;
        var serverConnectionString = sqlServer
            ? new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString
            : new NpgsqlConnectionStringBuilder(database.ConnectionString) { Database = "postgres" }.ConnectionString;
        await using var server = NewConnection(database.Provider, serverConnectionString);
        await server.OpenAsync(Ct);
        await using var command = server.CreateCommand();
        command.CommandText = sqlServer
            ? "SELECT COUNT(*) FROM sys.databases WHERE name = @name"
            : "SELECT COUNT(*) FROM pg_database WHERE datname = @name";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "name";
        parameter.Value = name;
        command.Parameters.Add(parameter);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture) > 0;
    }

    private static ItemsContext NewContext(TestDatabase database, bool sharedConnection = false) =>
        new(database.Use(new DbContextOptionsBuilder<ItemsContext>(), sharedConnection).Options);

    public sealed class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;
    }

    public sealed class ItemsContext(DbContextOptions<ItemsContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();
    }
}

using System.Net;
using LittleMonkeyGene.Samples.Shop;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The whole generated schema, as a client fetches it from <c>GET /graphql?sdl</c>, against a checked-in snapshot:
/// names, types, nullability and descriptions are client-visible API. The snapshots are copied to the output
/// directory and read from there, never through the source path, which CI builds map to <c>/_/</c>.
/// </summary>
public sealed class SchemaSnapshotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Shop_schema_is_unchanged()
    {
        await using var host = await GraphQLTestHost.StartAsync(environment: "Production", introspection: false);

        using var client = host.Client();
        var sdl = await SdlAsync(client);

        Normalize(sdl).Should().Be(Snapshot("shop.graphql"));
    }

    [Fact]
    public async Task Shop_schema_with_entity_actions_is_unchanged()
    {
        // An action bound to Supplier, which has a concurrency token: its input has the key and the concurrencyToken.
        await using var host = await GraphQLTestHost.StartAsync(
            services: s => s.AddScoped<RenameSupplier>(),
            model: m => m.BoundAction<RenameSupplier, Supplier, RenameSupplierArgs, Supplier>("Rename", _ => { }),
            operations:
            [
                new OperationEntry<RenameSupplierArgs>(
                    "Rename",
                    typeof(RenameSupplier),
                    typeof(Supplier),
                    [new ParameterEntry("Name", typeof(string), false, false, null)],
                    [],
                    true,
                    v => new RenameSupplierArgs((string)v["Name"]!)),
            ],
            environment: "Production",
            introspection: false);

        using var client = host.Client();
        var sdl = await SdlAsync(client);

        Normalize(sdl).Should().Be(Snapshot("shop-actions.graphql"));
    }

    [Fact]
    public async Task Ledger_schema_is_unchanged()
    {
        await using var host = await LedgerHost.StartAsync();

        var sdl = await host.SdlAsync();

        // On SQL Server and PostgreSQL, Branch has the concurrency token the server generates (DatabaseTokens); on SQLite
        // it has none, so its update and delete inputs differ.
        Normalize(sdl).Should().Be(Snapshot(TestProviders.IsServer ? "ledger.server.graphql" : "ledger.sqlite.graphql"));
    }

    private static async Task<string> SdlAsync(HttpClient client)
    {
        using var response = await client.GetAsync(GraphQLClient.Path + "?sdl", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static string Snapshot(string name)
        => Normalize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Http", "Snapshots", name)));

    // Line endings as Git checks them out, and the final newline an editor adds to a snapshot (.editorconfig).
    private static string Normalize(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n');
}

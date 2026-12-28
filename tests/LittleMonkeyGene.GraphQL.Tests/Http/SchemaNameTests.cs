using System.Net.Http.Json;
using System.Text.Json;
using LittleMonkeyGene.Testing;
using LittleMonkeyGene.Testing.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using First = LittleMonkeyGene.GraphQL.Tests.Models.First;
using Second = LittleMonkeyGene.GraphQL.Tests.Models.Second;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The Hot Chocolate schema of a context is named with the context's namespace, so that two contexts with one name in
/// two namespaces each get their own schema.
/// </summary>
public sealed class SchemaNameTests
{
    private static readonly IReadOnlyList<EntitySetEntry> Widgets =
    [
        new EntitySetEntry<Widget>(
            "Widgets",
            () => new Widget(),
            () => new Widget(),
            [
                new PropertyEntry<Widget, string>("Code", e => e.Code, e => e.Code, (e, v) => e.Code = v),
                new PropertyEntry<Widget, string>("Label", e => e.Label, e => e.Label, (e, v) => e.Label = v),
            ],
            []),
    ];

    private static readonly IReadOnlyList<EntitySetEntry> Gadgets =
    [
        new EntitySetEntry<Second.Gadget>(
            "Gadgets",
            () => new Second.Gadget(),
            () => new Second.Gadget(),
            [
                new PropertyEntry<Second.Gadget, int>("Id", e => e.Id, e => e.Id, (e, v) => e.Id = v),
                new PropertyEntry<Second.Gadget, string>("Name", e => e.Name, e => e.Name, (e, v) => e.Name = v),
            ],
            []),
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_schema_name_is_the_namespace_and_the_generated_name_joined_by_double_underscores()
        => GraphQLService<First.Db>.SchemaName.Should().Be("LittleMonkeyGene__GraphQL__Tests__Models__First__Db");

    [Fact]
    public async Task Two_contexts_with_one_name_serve_their_own_schemas()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddTestModel<First.Db>(b => b.Entity<Widget>("Widgets", _ => { }));
        builder.Services.AddTestModel<Second.Db>(b => b.Entity<Second.Gadget>("Gadgets", _ => { }));

        // Introspection only: no query reaches the database, so the provider does not matter.
        builder.Services.AddDbContext<First.Db>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddDbContext<Second.Db>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddGraphQLApi<First.Db>(() => Widgets).DisableIntrospection(false);
        builder.Services.AddGraphQLApi<Second.Db>(() => Gadgets).DisableIntrospection(false);
        await using var app = builder.Build();
        app.MapGraphQLApi<First.Db>("first");
        app.MapGraphQLApi<Second.Db>("second");
        await app.StartAsync(Ct);
        var client = app.GetTestClient();

        var first = await QueryFieldsAsync(client, "/first");
        var second = await QueryFieldsAsync(client, "/second");

        first.Should().Contain("widgets").And.NotContain("gadgets");
        second.Should().Contain("gadgets").And.NotContain("widgets");
    }

    private static async Task<IReadOnlyList<string?>> QueryFieldsAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsJsonAsync(path, new { query = """{ __type(name: "Query") { fields { name } } }""" }, Ct);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var fields = json.RootElement.GetProperty("data").GetProperty("__type").GetProperty("fields");
        return [.. fields.EnumerateArray().Select(f => f.GetProperty("name").GetString())];
    }
}

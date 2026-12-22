using System.Net;
using LittleMonkeyGene.Testing.Hosting;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

/// <summary>
/// The SDL endpoint a client fetches the schema from, in the Production environment where introspection is off.
/// </summary>
public sealed class SchemaDocumentTests
{
    [Fact]
    public async Task Sdl_is_served_outside_development()
    {
        await using var host = await GraphQLTestHost.StartAsync(environment: "Production", introspection: false);
        using var client = host.Client();

        using var response = await client.GetAsync("/graphql?sdl", TestContext.Current.CancellationToken);
        var sdl = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType.Should().NotBeNull();
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/graphql");
        sdl.Should().Contain("type Query").And.Contain("discontinueProduct");
    }

    [Fact]
    public async Task Introspection_is_off_outside_development()
    {
        await using var host = await GraphQLTestHost.StartAsync(environment: "Production", introspection: false);
        using var client = host.Client();

        var response = await client.QueryAsync("{ __schema { queryType { name } } }", cancellationToken: TestContext.Current.CancellationToken);

        response.ErrorCodes.Should().Equal("HC0046");
        response.Data.ValueKind.Should().NotBe(System.Text.Json.JsonValueKind.Object);
    }
}

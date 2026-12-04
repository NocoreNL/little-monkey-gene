using HotChocolate.Resolvers;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.GraphQL.Tests.Http.ReadTests;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class ParallelTests
{
    private const string TwoRootFields =
        "{ a: products { nodes { id name category { name } } } b: categories { nodes { id name products { name } } } operationLock }";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Root_fields_share_the_request_context_one_after_another_without_a_factory()
    {
        await using var host = await GraphQLTestHost.StartAsync(schema: s => s.AddTypeExtension<LockField>());
        var client = host.Client(tenant: "1");

        for (var i = 0; i < 50; i++)
        {
            var response = await client.QueryAsync(TwoRootFields, cancellationToken: Ct);

            response.ErrorList.Should().BeEmpty($"request {i} must not meet an EF concurrency exception");
            Nodes(response.Data, "a").Should().HaveCount(2);
            Nodes(response.Data, "b").Should().HaveCount(2);
            response.Data.GetProperty("operationLock").GetBoolean().Should().BeTrue();
        }
    }

    [Fact]
    public async Task With_a_context_factory_operations_take_no_lock_and_both_fields_answer()
    {
        await using var host = await GraphQLTestHost.StartAsync(schema: s => s.AddTypeExtension<LockField>(), factory: true);
        var client = host.Client(tenant: "1");

        for (var i = 0; i < 10; i++)
        {
            var response = await client.QueryAsync(TwoRootFields, cancellationToken: Ct);

            response.ErrorList.Should().BeEmpty();
            Nodes(response.Data, "a").Should().HaveCount(2);
            Nodes(response.Data, "b").Should().HaveCount(2);
            response.Data.GetProperty("operationLock").GetBoolean().Should().BeFalse("each operation gets its own context");
        }
    }

    /// <summary>
    /// A host field that tells whether the request's operations take the lock.
    /// </summary>
    [ExtendObjectType("Query")]
    public sealed class LockField
    {
        /// <summary>
        /// Tells whether the request has an operation lock.
        /// </summary>
        /// <param name="context">The resolver context.</param>
        /// <returns>Whether the operations of the request run one after another.</returns>
        public bool OperationLock(IResolverContext context) => GraphQLRequestState.Get(context).OperationLock is not null;
    }
}

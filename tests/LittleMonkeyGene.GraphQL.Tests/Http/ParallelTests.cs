using HotChocolate.Resolvers;
using HotChocolate.Types;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.GraphQL.Tests.Http.ReadTests;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class ParallelTests
{
    // A list and a lookup of products and a list of categories: three operations, each passing the overlap probe once.
    private const string ThreeRootFields =
        "{ a: products { nodes { id name } } b: product(id: 1) { name } c: categories { nodes { id name } } operationLock }";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Root_fields_run_their_operations_one_after_another_without_a_factory()
    {
        var probe = new OverlapProbe();
        await using var host = await StartAsync(probe, factory: false);
        var client = host.Client(tenant: "1");

        for (var i = 0; i < 20; i++)
        {
            var response = await client.QueryAsync(ThreeRootFields, cancellationToken: Ct);

            response.ErrorList.Should().BeEmpty($"request {i} must not meet an EF concurrency exception");
            Nodes(response.Data, "a").Should().HaveCount(2);
            response.Data.GetProperty("b").GetProperty("name").GetString().Should().Be("Hammer");
            Nodes(response.Data, "c").Should().HaveCount(2);
            response.Data.GetProperty("operationLock").GetBoolean().Should().BeTrue();
        }

        probe.Calls.Should().Be(60, "every root field ran one operation through the probe");
        probe.MaxInside.Should().Be(1, "the operations of a request sharing its context never overlap");
    }

    [Fact]
    public async Task With_a_context_factory_operations_take_no_lock_and_share_the_hook_instance()
    {
        var probe = new OverlapProbe();
        await using var host = await StartAsync(probe, factory: true);
        var client = host.Client(tenant: "1");

        for (var i = 0; i < 10; i++)
        {
            var response = await client.QueryAsync(ThreeRootFields, cancellationToken: Ct);

            response.ErrorList.Should().BeEmpty();
            Nodes(response.Data, "a").Should().HaveCount(2);
            response.Data.GetProperty("b").GetProperty("name").GetString().Should().Be("Hammer");
            Nodes(response.Data, "c").Should().HaveCount(2);
            response.Data.GetProperty("operationLock").GetBoolean().Should().BeFalse("each operation gets its own context");
        }

        probe.Calls.Should().Be(30, "every root field ran through the same singleton hook");
    }

    private static Task<GraphQLTestHost> StartAsync(OverlapProbe probe, bool factory)
        => GraphQLTestHost.StartAsync(
            categories: c => c.Authorize<OverlapAuthorizer>(),
            products: p => p.Authorize<OverlapAuthorizer>(),
            services: s => s.AddSingleton(probe).AddSingleton<OverlapAuthorizer>(),
            schema: s => s.AddTypeExtension<LockField>(),
            factory: factory);

    /// <summary>
    /// Counts the calls inside <see cref="OverlapAuthorizer"/> and the most that were inside at once.
    /// </summary>
    public sealed class OverlapProbe
    {
        private int _inside;
        private int _maxInside;
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public int MaxInside => Volatile.Read(ref _maxInside);

        public async Task RunAsync()
        {
            Interlocked.Increment(ref _calls);
            var inside = Interlocked.Increment(ref _inside);
            int max;
            while ((max = Volatile.Read(ref _maxInside)) < inside && Interlocked.CompareExchange(ref _maxInside, inside, max) != max)
            {
            }

            try
            {
                // Long enough for a root field running beside this one to reach the probe too.
                await Task.Delay(20);
            }
            finally
            {
                Interlocked.Decrement(ref _inside);
            }
        }
    }

    /// <summary>
    /// A singleton read authorizer of products and categories that passes every call through the probe.
    /// </summary>
    /// <param name="probe">The probe.</param>
    public sealed class OverlapAuthorizer(OverlapProbe probe) : IAuthorize<Product>, IAuthorize<Category>
    {
        async ValueTask<HookResult> IAuthorize<Product>.Authorize(AuthorizeContext context)
        {
            await probe.RunAsync();
            return HookResult.Continue;
        }

        async ValueTask<HookResult> IAuthorize<Category>.Authorize(AuthorizeContext context)
        {
            await probe.RunAsync();
            return HookResult.Continue;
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

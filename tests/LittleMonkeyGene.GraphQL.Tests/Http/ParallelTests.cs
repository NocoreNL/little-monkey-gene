using HotChocolate.Resolvers;
using HotChocolate.Types;
using LittleMonkeyGene.Samples.Shop;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static LittleMonkeyGene.GraphQL.Tests.Http.ReadTests;

namespace LittleMonkeyGene.GraphQL.Tests.Http;

public sealed class ParallelTests
{
    // A list and a lookup of products and a list of categories: three operations, each passing the overlap probe once.
    private const string ThreeRootFields =
        "{ a: products { nodes { id name } } b: product(id: 1) { name } c: categories { nodes { id name } } sharesContext }";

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
            response.Data.GetProperty("sharesContext").GetBoolean().Should().BeTrue();
        }

        probe.Calls.Should().Be(60, "every root field ran one operation through the probe");
        probe.MaxInside.Should().Be(1, "the operations of a request sharing its context never overlap");
    }

    [Fact]
    public async Task With_a_context_factory_operations_get_their_own_context_and_share_the_hook_instance()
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
            response.Data.GetProperty("sharesContext").GetBoolean().Should().BeFalse("each operation gets its own context");
        }

        probe.Calls.Should().Be(30, "every root field ran through the same singleton hook");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Aliased_root_fields_load_only_what_fits_the_request_cap(bool factory)
    {
        var probe = new OverlapProbe();

        // Each alias reserves two (one more than its page of one) and answers one; four fit the request.
        await using var host = await StartAsync(probe, factory, o =>
        {
            o.PageSize = 1;
            o.MaxEntitiesPerField = 4;
            o.MaxEntitiesPerRequest = 4;
        });
        var aliases = Enumerable.Range(0, 10).Select(i => "p" + i).ToList();
        var query = "{ " + string.Join(" ", aliases.Select(a => a + ": products(first: 1) { nodes { id } }")) + " }";

        for (var request = 0; request < 2; request++)
        {
            var calls = probe.Calls;
            var response = await host.Client(tenant: "1").QueryAsync(query, cancellationToken: Ct);

            var answered = aliases.Where(a => response.Data.GetProperty(a).ValueKind == System.Text.Json.JsonValueKind.Object).ToList();
            response.ErrorCodes.Should().AllBe("INVALID_ARGUMENT");
            response.ErrorList.Should().HaveCount(aliases.Count - answered.Count);
            answered.Should().NotBeEmpty().And.HaveCountLessThanOrEqualTo(4);
            answered.Should().AllSatisfy(a => Nodes(response.Data, a).Should().ContainSingle());

            // The authorizer runs once per operation that loads: every load is an answered field, so nothing was
            // loaded and then thrown away, and the refused fields never reached the database.
            (probe.Calls - calls).Should().Be(answered.Count, $"request {request} loads only the fields that fit");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_a_field_is_refused_over_the_request_cap_no_further_field_loads(bool factory)
    {
        var probe = new OverlapProbe();

        // One operation at a time with a factory too, so that the fields reserve in order.
        await using var host = await StartAsync(probe, factory, o =>
        {
            o.PageSize = 5;
            o.MaxEntitiesPerField = 5;
            o.MaxEntitiesPerRequest = 5;
            o.MaxConcurrentOperations = 1;
        });

        // a takes one of five; b reserves the four left, loads five (the hammer and the saw with their three stock
        // levels), does not fit and exhausts the cap; c and d, one entity each, would fit what b did not use but are
        // refused before they load.
        var response = await host.Client(tenant: "1").QueryAsync(
            "{ a: product(id: 1) { name } b: products { nodes { name stockLevels { quantity } } } c: product(id: 1) { name } d: product(id: 2) { name } }",
            cancellationToken: Ct);

        response.Data.GetProperty("a").GetProperty("name").GetString().Should().Be("Hammer");
        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT", "INVALID_ARGUMENT", "INVALID_ARGUMENT");
        response.ErrorList.Select(e => e.GetProperty("path")[0].GetString()).Should().BeEquivalentTo(["b", "c", "d"]);
        probe.Calls.Should().Be(2, "only a and b loaded; after b's refusal nothing loads");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fields_refused_by_their_own_cap_still_drain_the_request_cap(bool factory)
    {
        var probe = new OverlapProbe();

        // One operation at a time with a factory too, so that the fields reserve in order.
        await using var host = await StartAsync(probe, factory, o =>
        {
            o.PageSize = 2;
            o.MaxEntitiesPerField = 2;
            o.MaxEntitiesPerRequest = 10;
            o.MaxConcurrentOperations = 1;
        });

        // Each alias loads the hammer and the saw with their three stock levels: five entities, over the field's cap
        // of two. The first two are charged five each and refused by the field's cap; that drains the request's ten,
        // so the other four are refused before they load.
        var aliases = Enumerable.Range(0, 6).Select(i => "p" + i).ToList();
        var query = "{ " + string.Join(" ", aliases.Select(a => a + ": products { nodes { name stockLevels { quantity } } }")) + " }";

        var response = await host.Client(tenant: "1").QueryAsync(query, cancellationToken: Ct);

        response.ErrorCodes.Should().HaveCount(6).And.AllBe("INVALID_ARGUMENT");
        var messages = response.ErrorList.Select(e => e.GetProperty("message").GetString()!).ToList();
        messages.Count(m => m.Contains("most one root field", StringComparison.Ordinal)).Should().Be(2);
        messages.Count(m => m.Contains("most one request", StringComparison.Ordinal)).Should().Be(4);
        probe.Calls.Should().Be(2, "the fields refused by their own cap were charged what they loaded");
    }

    [Fact]
    public async Task With_real_parallelism_loads_stay_within_the_documented_bound()
    {
        const int Concurrent = 4;
        const int RequestCap = 10;
        var probe = new OverlapProbe();
        await using var host = await StartAsync(probe, factory: true, o =>
        {
            o.PageSize = 5;
            o.MaxEntitiesPerField = 5;
            o.MaxEntitiesPerRequest = RequestCap;
            o.MaxConcurrentOperations = Concurrent;
        });

        // Each alias reserves two (a page of one and its look-ahead row) and loads five: the hammer with its two stock
        // levels and the saw with its one. At most two such loads fit the request's cap.
        const int PerField = 5;
        var aliases = Enumerable.Range(0, 12).Select(i => "p" + i).ToList();
        var query = "{ " + string.Join(" ", aliases.Select(a => a + ": products(first: 1) { nodes { stockLevels { quantity } } }")) + " }";

        for (var request = 0; request < 8; request++)
        {
            var calls = probe.Calls;
            var response = await host.Client(tenant: "1").QueryAsync(query, cancellationToken: Ct);

            var loads = probe.Calls - calls;
            var answered = aliases.Count(a => response.Data.GetProperty(a).ValueKind == System.Text.Json.JsonValueKind.Object);
            response.ErrorCodes.Should().AllBe("INVALID_ARGUMENT");
            response.ErrorList.Should().HaveCount(aliases.Count - answered);
            (answered * PerField).Should().BeLessThanOrEqualTo(RequestCap, $"request {request} answers within the cap");
            loads.Should().BeLessThanOrEqualTo((RequestCap / PerField) + Concurrent, $"request {request}: the fields that fit, plus the ones loading side by side when the cap ran out");
            loads.Should().BeGreaterThanOrEqualTo(answered);
            probe.MaxInside.Should().BeLessThanOrEqualTo(Concurrent);
        }

        probe.MaxInside.Should().BeGreaterThan(1, "the fields really ran side by side");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task With_a_context_factory_at_most_MaxConcurrentOperations_run_at_once(int max)
    {
        var probe = new OverlapProbe();
        await using var host = await StartAsync(probe, factory: true, o => o.MaxConcurrentOperations = max);
        var query = "{ " + string.Join(" ", Enumerable.Range(0, 10).Select(i => $"p{i}: products {{ nodes {{ id }} }}")) + " }";

        var response = await host.Client(tenant: "1").QueryAsync(query, cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        probe.Calls.Should().Be(10);
        probe.MaxInside.Should().BeInRange(1, max, "the request's operations wait for one of its slots");
    }

    [Fact]
    public async Task The_default_bounds_operations_with_a_context_factory_to_four()
    {
        new GraphQLOptions().MaxConcurrentOperations.Should().Be(4);
        var probe = new OverlapProbe();
        await using var host = await StartAsync(probe, factory: true);
        var query = "{ " + string.Join(" ", Enumerable.Range(0, 12).Select(i => $"p{i}: products {{ nodes {{ id }} }}")) + " }";

        var response = await host.Client(tenant: "1").QueryAsync(query, cancellationToken: Ct);

        response.ErrorList.Should().BeEmpty();
        probe.Calls.Should().Be(12);
        probe.MaxInside.Should().BeInRange(2, 4, "the fields run side by side, four at most");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Root_fields_over_the_limit_are_refused_before_any_work(bool factory)
    {
        var probe = new OverlapProbe();
        await using var host = await StartAsync(probe, factory, o => o.MaxRootFieldsPerRequest = 3);
        var aliases = new[] { "a", "b", "c", "d", "e" };
        var query = "{ a: products { nodes { id } } b: product(id: 1) { name } c: categories { nodes { id } } "
            + "d: products { nodes { id } } e: product(id: 1) { name } sharesContext }";

        var response = await host.Client(tenant: "1").QueryAsync(query, cancellationToken: Ct);

        var refused = aliases.Where(a => response.Data.GetProperty(a).ValueKind == System.Text.Json.JsonValueKind.Null).ToList();
        refused.Should().HaveCount(2);
        response.ErrorCodes.Should().Equal("INVALID_ARGUMENT", "INVALID_ARGUMENT");
        response.ErrorList.Should().AllSatisfy(e => e.GetProperty("message").GetString().Should().Contain("more than 3 root fields"));
        probe.Calls.Should().Be(3, "the refused fields ran no operation");
        response.Data.GetProperty("sharesContext").GetBoolean().Should().Be(!factory, "the host's own fields do not count");
    }

    private static Task<GraphQLTestHost> StartAsync(OverlapProbe probe, bool factory, Action<GraphQLOptions>? options = null)
        => GraphQLTestHost.StartAsync(
            categories: c => c.Authorize<OverlapAuthorizer>(),
            products: p => p.Authorize<OverlapAuthorizer>(),
            services: s => s.AddSingleton(probe).AddSingleton<OverlapAuthorizer>(),
            options: options,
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
    /// A host field that tells whether the request's operations share its context.
    /// </summary>
    [ExtendObjectType("Query")]
    public sealed class LockField
    {
        /// <summary>
        /// Tells whether the operations of the request share its context: they do when the request's services resolve
        /// no context factory, the lookup the adapter makes when the request arrives.
        /// </summary>
        /// <param name="context">The resolver context.</param>
        /// <returns>Whether the operations of the request share its context.</returns>
        public bool SharesContext(IResolverContext context)
            => context.Services.GetService<IDbContextFactory<ShopContext>>() is null;
    }
}

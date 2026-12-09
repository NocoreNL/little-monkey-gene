using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// The API configuration applied by the model: <see cref="ConfiguredSalesContext"/> hides <c>Addresses</c> (and with it
/// <c>Customer.Address</c> and <c>OrderLine.ShipTo</c>), makes <c>OrderLines</c> nested-only and hides
/// <c>Order.Customer</c>.
/// </summary>
public sealed class ConfiguredApiTests : IDisposable
{
    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private ServiceProvider? _provider;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SalesDb Db { get; } = SalesDb.CreateSeeded();

    private ApiCaller<SalesContext> Caller
        => (_provider ??= Build()).GetRequiredService<IApi<SalesContext>>().For(User).With(new Tenant(1));

    [Fact]
    public void Build_drops_hidden_types_and_navigations_and_marks_nested_only_types()
    {
        var model = Configured();

        model.FindEntity(typeof(Address)).Should().BeNull();
        model.FindEntity("Addresses").Should().BeNull();
        model.FindNavigation(typeof(Customer), "Address").Should().BeNull();
        model.FindNavigation(typeof(OrderLine), "ShipTo").Should().BeNull();
        model.FindNavigation(typeof(Order), "Customer").Should().BeNull();
        model.FindNavigation(typeof(Order), "Lines").Should().NotBeNull();
        model.FindEntity(typeof(OrderLine))!.NestedOnly.Should().BeTrue();
        model.FindEntity(typeof(Order))!.NestedOnly.Should().BeFalse();
        model.IsNestedOnly(typeof(OrderLine)).Should().BeTrue();
        model.IsNestedOnly(typeof(Order)).Should().BeFalse();
        model.IsNestedOnly(typeof(Address)).Should().BeFalse();

        var omissions = model.ConfiguredOmissions;
        omissions.IsHidden(typeof(Address)).Should().BeTrue();
        omissions.IsHidden(typeof(OrderLine)).Should().BeFalse();
        omissions.OmitsNavigation(typeof(Order), "Customer", typeof(Customer)).Should().BeTrue();
        omissions.OmitsNavigation(typeof(Customer), "Address", typeof(Address)).Should().BeTrue();
        omissions.OmitsNavigation(typeof(OrderLine), "ShipTo", typeof(Address)).Should().BeTrue();
        omissions.OmitsNavigation(typeof(Order), "Lines", typeof(OrderLine)).Should().BeFalse();
        omissions.OmitsNavigation(typeof(Customer), "Note", typeof(CustomerNote)).Should().BeFalse();
    }

    [Fact]
    public void Unconfigured_model_omits_nothing()
    {
        var model = SalesModel.Build();

        model.ConfiguredOmissions.IsHidden(typeof(Address)).Should().BeFalse();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Order), "Customer", typeof(Customer)).Should().BeFalse();
        model.IsNestedOnly(typeof(OrderLine)).Should().BeFalse();
    }

    [Fact]
    public async Task Hidden_type_is_not_found_in_process()
    {
        var query = await Caller.Query<Address>().ToListAsync(Ct);
        var insert = await Caller.InsertAsync(new Address { Id = 9, City = "Utrecht", TenantId = 1 }, Ct);
        var update = await Caller.UpdateAsync<Address>(1, c => c.Set(a => a.City, "Utrecht"), cancellationToken: Ct);
        var replace = await Caller.ReplaceAsync(new Address { Id = 1, City = "Utrecht", TenantId = 1 }, cancellationToken: Ct);
        var delete = await Caller.DeleteAsync<Address>(1, cancellationToken: Ct);

        foreach (var problem in new[] { query.Problem, insert.Problem, update.Problem, replace.Problem, delete.Problem })
        {
            problem!.Kind.Should().Be(ProblemKind.NotFound);
            problem.Message.Should().Be("There is no entity set of Address.");
        }

        var hop = () => Caller.Query<Customer>().Select(c => c.Address);
        hop.Should().Throw<NotSupportedException>()
            .WithMessage("'c => c.Address' is not supported: the lambda must read one registered reference navigation of Customer on its parameter.");

        await using var check = Db.NewContext();
        (await check.Addresses.SingleAsync(a => a.Id == 1, Ct)).City.Should().Be("Amsterdam");
    }

    [Fact]
    public void Hidden_navigation_hop_is_refused()
    {
        var hop = () => Caller.Query<Order>().Select(o => o.Customer);

        hop.Should().Throw<NotSupportedException>()
            .WithMessage("'o => o.Customer' is not supported: the lambda must read one registered reference navigation of Order on its parameter.");
    }

    [Fact]
    public async Task Hidden_navigation_in_a_lambda_is_refused()
    {
        var throughHiddenNavigation = () => Caller.Query<Order>().Where(o => o.Customer!.Name == "Bob").ToListAsync(Ct);
        var toHiddenType = () => Caller.Query<Customer>().Where(c => c.Address!.City == "Berlin").ToListAsync(Ct);

        await throughHiddenNavigation.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*the navigation Order.Customer is not registered in the API model*");
        await toHiddenType.Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*the navigation Customer.Address is not registered in the API model*");
    }

    [Fact]
    public async Task Nested_only_root_and_writes_are_not_found_but_hops_work()
    {
        var query = await Caller.Query<OrderLine>().ToListAsync(Ct);
        var count = await Caller.Query<OrderLine>().CountAsync(Ct);
        var insert = await Caller.InsertAsync(new OrderLine { Id = 9, OrderId = 1, ProductName = "Nail", Quantity = 1, TenantId = 1 }, Ct);
        var update = await Caller.UpdateAsync<OrderLine>(1, c => c.Set(l => l.Quantity, 2), cancellationToken: Ct);
        var replace = await Caller.ReplaceAsync(new OrderLine { Id = 1, OrderId = 1, ProductName = "Hammer", Quantity = 3, TenantId = 1 }, cancellationToken: Ct);
        var delete = await Caller.DeleteAsync<OrderLine>(1, cancellationToken: Ct);

        foreach (var problem in new[] { query.Problem, count.Problem, insert.Problem, update.Problem, replace.Problem, delete.Problem })
        {
            problem!.Kind.Should().Be(ProblemKind.NotFound);
            problem.Message.Should().Be("There is no entity set of OrderLine.");
        }

        var hopped = await Caller.Query<Order>().SelectMany(o => o.Lines).OrderBy(l => l.ProductName).ToListAsync(Ct);
        hopped.Value.Select(l => l.ProductName).Should().Equal("Hammer", "Saw");

        var throughLambda = await Caller.Query<Order>().Where(o => o.Lines.Any(l => l.Quantity == 2)).ToListAsync(Ct);
        throughLambda.Value.Select(o => o.Id).Should().Equal(3);

        await using var check = Db.NewContext();
        (await check.OrderLines.CountAsync(Ct)).Should().Be(4);
        (await check.OrderLines.SingleAsync(l => l.Id == 1, Ct)).Quantity.Should().Be(1);
    }

    [Fact]
    public async Task Adapters_read_operation_results_again_in_a_nested_only_set_through_its_filters()
    {
        // The adapters' entry point for reading returned entities again lifts only the nested-only refusal: the tenant
        // filter still hides the other tenant's lines, and a hidden set is still not found.
        IApiCaller caller = Caller;

        var lines = await caller.ReadAgain<OrderLine>().OrderBy(l => l.Id).ToListAsync(Ct);
        var addresses = await caller.ReadAgain<Address>().ToListAsync(Ct);
        var query = await Caller.Query<OrderLine>().ToListAsync(Ct);

        lines.Value.Select(l => l.Id).Should().Equal(1, 3);
        addresses.Problem!.Message.Should().Be("There is no entity set of Address.");
        query.Problem!.Message.Should().Be("There is no entity set of OrderLine.");
    }

    [Fact]
    public async Task Nested_only_type_is_addressable_at_the_root_inside_an_operation()
    {
        var api = (IApiCaller)Caller;
        var call = new OperationCall(api.Model.FindOperation("CountLines", null)!, NoArgs.Value);

        var result = await api.InvokeAsync(call, Ct);

        result.Problem.Should().BeNull();
        result.Value.Value.Should().Be(2);
    }

    [Fact]
    public async Task Operation_bound_to_nested_only_type_is_not_found_at_the_top_level_in_process()
    {
        LineName.Ran = false;
        var byKey = await Caller.InvokeOperationAsync<string>("LineName", typeof(OrderLine), 1, null, NoArgs.Value, Ct);
        var wholeSet = await Caller.InvokeOperationAsync<int>("CountOrderLines", typeof(OrderLine), null, null, NoArgs.Value, Ct);
        var composed = await Caller.ComposeOperation<OrderLine>("LargeLines", typeof(OrderLine), null, NoArgs.Value).ToListAsync(Ct);

        foreach (var problem in new[] { byKey.Problem, wholeSet.Problem, composed.Problem })
        {
            problem!.Kind.Should().Be(ProblemKind.NotFound);
            problem.Message.Should().Be("There is no entity set of OrderLine.");
        }

        LineName.Ran.Should().BeFalse();
    }

    [Fact]
    public async Task Operation_bound_to_nested_only_type_runs_on_a_collection_reached_through_a_navigation()
    {
        var lines = Caller.Query<Order>().SelectMany(o => o.Lines);

        var result = await Caller.InvokeOperationAsync<int>("CountOrderLines", typeof(OrderLine), null, lines, NoArgs.Value, Ct);

        result.Problem.Should().BeNull();
        result.Value.Should().Be(2); // tenant 1: Hammer, Saw
    }

    [Fact]
    public async Task Nested_only_type_is_readable_through_ctx_Query_and_writable_through_ctx_Api_inside_an_operation()
    {
        var api = (IApiCaller)Caller;

        var read = await api.InvokeAsync(new OperationCall(api.Model.FindOperation("ReadLines", null)!, NoArgs.Value), Ct);
        var write = await api.InvokeAsync(new OperationCall(api.Model.FindOperation("AddLine", null)!, NoArgs.Value), Ct);

        read.Problem.Should().BeNull();
        read.Value.Value.Should().Be(2);
        write.Problem.Should().BeNull();
        await using var check = Db.NewContext();
        (await check.OrderLines.SingleAsync(l => l.Id == 9, Ct)).ProductName.Should().Be("Nail");
    }

    [Fact]
    public async Task Hidden_type_is_not_found_through_ctx_Api_and_ctx_Query()
    {
        var api = (IApiCaller)Caller;

        var viaApi = await api.InvokeAsync(new OperationCall(api.Model.FindOperation("QueryAddresses", null)!, NoArgs.Value), Ct);
        var viaQuery = () => api.InvokeAsync(new OperationCall(api.Model.FindOperation("SetOfAddresses", null)!, NoArgs.Value), Ct);

        viaApi.Problem!.Kind.Should().Be(ProblemKind.NotFound);
        viaApi.Problem.Message.Should().Be("There is no entity set of Address.");
        await viaQuery.Should().ThrowAsync<InvalidOperationException>().WithMessage("There is no entity set of Address.");
    }

    [Fact]
    public void Value_result_carrying_a_hidden_type_stops_build()
    {
        var build = () => SalesModel.Build(extra: b => b
            .Function<AddressCard, NoArgs, Card>("AddressCard")
            .Function<AddressCollection, NoArgs, ICollection<Address>>("AddressCollection")
            .Function<AddressesByCity, NoArgs, Dictionary<string, Address>>("AddressesByCity")
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));

        var error = build.Should().Throw<InvalidOperationException>().Which.Message;
        error.Should().Contain("The operation AddressCard returns Card, which can carry entities without their filters")
            .And.Contain("The operation AddressCollection returns ICollection<Address>, which can carry entities without their filters")
            .And.Contain("The operation AddressesByCity returns Dictionary<String, Address>, which can carry entities without their filters");
    }

    [Theory]
    [InlineData(typeof(HideDogsContext), "Dog", "Animal")]
    [InlineData(typeof(HideAnimalsContext), "Animal", "Dog")]
    public void Hiding_part_of_an_inheritance_hierarchy_stops_build(Type context, string hidden, string exposed)
    {
        var build = () => Hierarchy(context).Build();

        build.Should().Throw<InvalidOperationException>().WithMessage(
            $"*ConfigureApi hides {hidden}, which shares an inheritance hierarchy with the exposed {exposed}; hide the whole hierarchy or none of it*");
    }

    [Fact]
    public void Hiding_the_whole_hierarchy_builds()
    {
        var model = Hierarchy(typeof(HideHierarchyContext)).Build();

        model.FindEntity(typeof(Animal)).Should().BeNull();
        model.FindEntity(typeof(Dog)).Should().BeNull();
        model.FindNavigation(typeof(Animal), "Owner").Should().BeNull();
    }

    [Theory]
    [InlineData(typeof(NestDogsContext), "Dog", "Animal")]
    [InlineData(typeof(NestAnimalsContext), "Animal", "Dog")]
    public void Nested_only_on_part_of_an_inheritance_hierarchy_stops_build(Type context, string nested, string topLevel)
    {
        var build = () => Hierarchy(context).Build();

        build.Should().Throw<InvalidOperationException>().WithMessage(
            $"*ConfigureApi marks {nested} nested-only, which shares an inheritance hierarchy with the top-level {topLevel}; mark the whole hierarchy or none of it*");
    }

    [Fact]
    public void Nested_only_on_the_whole_hierarchy_builds()
    {
        var model = Hierarchy(typeof(NestHierarchyContext)).Build();

        model.IsNestedOnly(typeof(Animal)).Should().BeTrue();
        model.IsNestedOnly(typeof(Dog)).Should().BeTrue();
    }

    [Fact]
    public void Hiding_a_navigation_through_a_derived_type_stops_build()
    {
        var build = () => Hierarchy(typeof(HideDogOwnerContext)).Build();

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*ConfigureApi hides Dog.Owner, which is registered on Animal; hide it as Hide<Animal>*");
    }

    [Fact]
    public void Operation_bound_to_hidden_type_stops_build()
    {
        var bound = () => SalesModel.Build(extra: b => b
            .BoundFunction<Geocode, Address, NoArgs, string>("Geocode")
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));
        var returning = () => SalesModel.Build(extra: b => b
            .Function<ListAddresses, NoArgs, IQueryable<Address>>("ListAddresses")
            .Function<FirstAddress, NoArgs, Address>("FirstAddress")
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));

        bound.Should().Throw<InvalidOperationException>()
            .WithMessage("*operation 'Geocode' is bound to Address, which ConfigureApi hides*");
        var error = returning.Should().Throw<InvalidOperationException>().Which.Message;
        error.Should().Contain("operation 'ListAddresses' (unbound) returns IQueryable<Address>, and ConfigureApi hides Address")
            .And.Contain("operation 'FirstAddress' (unbound) returns Address, and ConfigureApi hides Address");
    }

    [Fact]
    public void Operation_bound_to_nested_only_type_builds()
    {
        var model = SalesModel.Build(extra: b => b
            .CollectionFunction<CountOrderLines, OrderLine, NoArgs, int>("CountOrderLines")
            .Function<ListLines, NoArgs, IQueryable<OrderLine>>("ListLines")
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));

        model.FindOperation("CountOrderLines", typeof(OrderLine)).Should().NotBeNull();
        model.FindOperation("ListLines", null)!.Shape.Should().Be(ResultShape.Query);
    }

    [Fact]
    public void Hiding_a_navigation_that_is_not_registered_builds_and_validates()
    {
        // Customer.Note leads to CustomerNote, which has no set, so the API model does not register it.
        var model = SalesModel.Build(extra: b => b.Configure(static r => ApiConfiguration.Run<HideNoteContext>(r)));
        using var context = Db.NewContext();

        model.FindNavigation(typeof(Customer), "Note").Should().BeNull();
        model.ConfiguredOmissions.OmitsNavigation(typeof(Customer), "Note", typeof(CustomerNote)).Should().BeTrue();
        var validate = () => ApiModelValidator.Validate(model, context.Model);
        validate.Should().NotThrow();
    }

    [Fact]
    public void Hiding_a_property_that_is_not_a_navigation_stops_validation()
    {
        var model = SalesModel.Build(extra: b => b.Configure(static r => ApiConfiguration.Run<NonNavigationContext>(r)));
        using var context = Db.NewContext();

        var validate = () => ApiModelValidator.Validate(model, context.Model);

        validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().Equal(
            "ConfigureApi hides Order.Status, which is not a navigation in the model.");
    }

    [Fact]
    public void Configured_set_that_is_not_registered_stops_build()
    {
        var build = () => new ApiModelBuilder()
            .Entity<Customer>("Customers", _ => { })
            .Entity<Order>("Orders", _ => { })
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r))
            .Build();

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*ConfigureApi hides the entity set 'Addresses', which is not registered*")
            .WithMessage("*ConfigureApi makes the entity set 'OrderLines' nested-only, which is not registered*");
    }

    [Fact]
    public void Set_both_hidden_and_nested_only_stops_build()
    {
        var build = () => SalesModel.Build(extra: b => b.Configure(static r => ApiConfiguration.Run<ConflictingContext>(r)));

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*ConfigureApi both hides the entity set 'Addresses' and makes it nested-only*");
    }

    [Fact]
    public void Scope_through_hidden_navigation_stops_validation()
    {
        var model = SalesModel.Build(
            customer: c => c.ScopedFilter<OrderCustomerFilter>(),
            extra: b => b.Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));
        using var context = Db.NewContext();

        var validate = () => ApiModelValidator.Validate(model, context.Model);

        validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().Equal(
            "The scope of OrderCustomerFilter names Order.Customer, which ConfigureApi hides.");
    }

    [Fact]
    public void Base_scope_through_hidden_navigation_stops_validation()
    {
        // As for the direct scoped filter above: Order.Customer is the only way to a customer the hop names, and it is hidden.
        var model = SalesModel.Build(
            customer: c => c.ScopedBaseFilter<ITenantOwned, TenantViaOrderCustomer>(),
            extra: b => b.Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));
        using var context = Db.NewContext();

        var validate = () => ApiModelValidator.Validate(model, context.Model);

        validate.Should().Throw<ApiModelValidationException>().Which.Errors.Should().Equal(
            "The scope of TenantViaOrderCustomer names Order.Customer, which ConfigureApi hides on the way to Customer.");
    }

    [Fact]
    public void Base_hooks_on_a_hidden_type_are_dropped_with_it()
    {
        // Registered on Addresses, the base delete step and the base scope (whose hop never leads to an address) would
        // count; with Addresses hidden, their registrations go with the set, as direct ones do.
        using var context = Db.NewContext();
        var unconfigured = SalesModel.Build(address: BaseHooksOnAddresses);
        unconfigured.FindEntity(typeof(Address))!.HasDeleteHooks.Should().BeTrue();
        var validateUnconfigured = () => ApiModelValidator.Validate(unconfigured, context.Model);
        validateUnconfigured.Should().Throw<ApiModelValidationException>().Which.Errors.Should().ContainSingle()
            .Which.Should().Contain("does not lead to Address");

        var model = SalesModel.Build(
            address: BaseHooksOnAddresses,
            extra: b => b.Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));

        model.FindEntity(typeof(Address)).Should().BeNull();
        model.Entities.Should().NotContain(e => e.EntityType == typeof(Address));
        var validate = () => ApiModelValidator.Validate(model, context.Model);
        validate.Should().NotThrow();
    }

    public void Dispose()
    {
        _provider?.Dispose();
        Db.Dispose();
    }

    private static ApiModel Configured()
        => SalesModel.Build(extra: b => b
            .CallerContext<Tenant, TenantContext>()
            .Action<CountLines, NoArgs, int>("CountLines")
            .Action<AddLine, NoArgs, NoResult>("AddLine")
            .Action<QueryAddresses, NoArgs, int>("QueryAddresses")
            .AsyncFunction<ReadLines, NoArgs, int>("ReadLines")
            .AsyncFunction<SetOfAddresses, NoArgs, int>("SetOfAddresses")
            .BoundFunction<LineName, OrderLine, NoArgs, string>("LineName")
            .CollectionFunction<CountOrderLines, OrderLine, NoArgs, int>("CountOrderLines")
            .CollectionFunction<LargeLines, OrderLine, NoArgs, IQueryable<OrderLine>>("LargeLines")
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));

    private static void BaseHooksOnAddresses(EntityBuilder<Address> address)
        => address.ScopedBaseFilter<ITenantOwned, TenantViaOrderCustomer>().BaseBeforeDelete<ITenantOwned, TenantDeleteStep>();

    private static ApiModelBuilder Hierarchy(Type context)
    {
        Action<ApiConfigurationRecord> configure = context.Name switch
        {
            nameof(HideDogsContext) => static r => ApiConfiguration.Run<HideDogsContext>(r),
            nameof(HideAnimalsContext) => static r => ApiConfiguration.Run<HideAnimalsContext>(r),
            nameof(HideHierarchyContext) => static r => ApiConfiguration.Run<HideHierarchyContext>(r),
            nameof(NestDogsContext) => static r => ApiConfiguration.Run<NestDogsContext>(r),
            nameof(NestAnimalsContext) => static r => ApiConfiguration.Run<NestAnimalsContext>(r),
            nameof(NestHierarchyContext) => static r => ApiConfiguration.Run<NestHierarchyContext>(r),
            _ => static r => ApiConfiguration.Run<HideDogOwnerContext>(r),
        };
        return new ApiModelBuilder()
            .Entity<Animal>("Animals", _ => { })
            .Entity<Dog>("Dogs", _ => { })
            .Entity<Person>("People", _ => { })
            .Reference<Animal, Person>("Owner", a => a.Owner!)
            .Configure(configure);
    }

    private ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddDbContext<SalesContext>(o => Db.Database.Use(o));
        services.AddScoped<CurrentTenant>();
        services.AddScoped<TenantFilter>();
        services.AddScoped<TenantContext>();
        services.AddScoped<CountLines>();
        services.AddScoped<AddLine>();
        services.AddScoped<QueryAddresses>();
        services.AddScoped<ReadLines>();
        services.AddScoped<SetOfAddresses>();
        services.AddScoped<LineName>();
        services.AddScoped<CountOrderLines>();
        services.AddScoped<LargeLines>();
        services.AddSingleton(Configured());
        services.AddInProcessApi<SalesContext>();
        return services.BuildServiceProvider();
    }

    public sealed record Card(string Name, Address Home);

    public class Person
    {
        public int Id { get; set; }
    }

    public class Animal
    {
        public int Id { get; set; }

        public Person? Owner { get; set; }
    }

    public class Dog : Animal
    {
        public bool Barks { get; set; }
    }

    private class HierarchyContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Animal> Animals => Set<Animal>();

        public DbSet<Dog> Dogs => Set<Dog>();
    }

    private sealed class HideDogsContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<HideDogsContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideDogsContext> api) => api.Hide(db => db.Dogs);
    }

    private sealed class HideAnimalsContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<HideAnimalsContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideAnimalsContext> api) => api.Hide(db => db.Animals);
    }

    private sealed class HideHierarchyContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<HideHierarchyContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideHierarchyContext> api) => api.Hide(db => db.Animals).Hide(db => db.Dogs);
    }

    private sealed class NestDogsContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<NestDogsContext>
    {
        public static void ConfigureApi(ApiConfiguration<NestDogsContext> api) => api.NestedOnly(db => db.Dogs);
    }

    private sealed class NestAnimalsContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<NestAnimalsContext>
    {
        public static void ConfigureApi(ApiConfiguration<NestAnimalsContext> api) => api.NestedOnly(db => db.Animals);
    }

    private sealed class NestHierarchyContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<NestHierarchyContext>
    {
        public static void ConfigureApi(ApiConfiguration<NestHierarchyContext> api) => api.NestedOnly(db => db.Animals).NestedOnly(db => db.Dogs);
    }

    private sealed class HideDogOwnerContext(DbContextOptions options) : HierarchyContext(options), IConfigureApi<HideDogOwnerContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideDogOwnerContext> api) => api.Hide<Dog>(d => d.Owner);
    }

    private sealed class ConfiguredSalesContext(DbContextOptions<SalesContext> options)
        : SalesContext(options), IConfigureApi<ConfiguredSalesContext>
    {
        public static void ConfigureApi(ApiConfiguration<ConfiguredSalesContext> api) => api
            .Hide(db => db.Addresses)
            .NestedOnly(db => db.OrderLines)
            .Hide<Order>(o => o.Customer);
    }

    private sealed class NonNavigationContext(DbContextOptions<SalesContext> options)
        : SalesContext(options), IConfigureApi<NonNavigationContext>
    {
        // Status is a scalar; Note is a navigation of the EF model that the API model does not register.
        public static void ConfigureApi(ApiConfiguration<NonNavigationContext> api) => api
            .Hide<Order>(o => o.Status)
            .Hide<Customer>(c => c.Note);
    }

    private sealed class HideNoteContext(DbContextOptions<SalesContext> options)
        : SalesContext(options), IConfigureApi<HideNoteContext>
    {
        public static void ConfigureApi(ApiConfiguration<HideNoteContext> api) => api.Hide<Customer>(c => c.Note);
    }

    private sealed class ConflictingContext(DbContextOptions<SalesContext> options)
        : SalesContext(options), IConfigureApi<ConflictingContext>
    {
        public static void ConfigureApi(ApiConfiguration<ConflictingContext> api) => api
            .Hide(db => db.Addresses)
            .NestedOnly(db => db.Addresses);
    }

    private sealed class OrderCustomerFilter : IFilter<Customer>, IScoped<Customer>
    {
        public static void Scope(FilterScope<Customer> scope) => scope.Via<Order>(o => o.Customer);

        public Expression<Func<Customer, bool>> Filter(ReadContext context) => c => c.Age > 0;
    }

    private sealed class TenantViaOrderCustomer : IFilter<ITenantOwned>, IScoped<ITenantOwned>
    {
        public static void Scope(FilterScope<ITenantOwned> scope) => scope.Via<Order>(o => o.Customer);

        public Expression<Func<ITenantOwned, bool>> Filter(ReadContext context) => e => e.TenantId > 0;
    }

    private sealed class TenantDeleteStep : IBeforeDelete<ITenantOwned>
    {
        public ValueTask<HookResult> BeforeDelete(ITenantOwned item, WriteContext<ITenantOwned> context) => HookResult.Continue;
    }

    private sealed class CountLines : IAction<NoArgs, int>
    {
        public async ValueTask<ApiResult<int>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var count = await context.Api.Query<OrderLine>().CountAsync(cancellationToken);
            return count.IsSuccess ? ApiResult<int>.Success(count.Value) : ApiResult<int>.Failure(count.Problem!);
        }
    }

    private sealed class AddLine : IAction<NoArgs, NoResult>
    {
        public async ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var line = new OrderLine { Id = 9, OrderId = 1, ProductName = "Nail", Quantity = 1, TenantId = 1 };
            var inserted = await context.Api.InsertAsync(line, cancellationToken);
            return inserted.IsSuccess ? ApiResult<NoResult>.Success(NoResult.Value) : ApiResult<NoResult>.Failure(inserted.Problem!);
        }
    }

    private sealed class QueryAddresses : IAction<NoArgs, int>
    {
        public async ValueTask<ApiResult<int>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        {
            var count = await context.Api.Query<Address>().CountAsync(cancellationToken);
            return count.IsSuccess ? ApiResult<int>.Success(count.Value) : ApiResult<int>.Failure(count.Problem!);
        }
    }

    private sealed class ReadLines : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
            => await (await context.Query.SetAsync<OrderLine>(cancellationToken)).CountAsync(cancellationToken);
    }

    private sealed class SetOfAddresses : IAsyncFunction<NoArgs, int>
    {
        public async ValueTask<int> InvokeAsync(NoArgs args, FunctionContext context, CancellationToken cancellationToken)
            => await (await context.Query.SetAsync<Address>(cancellationToken)).CountAsync(cancellationToken);
    }

    private sealed class LineName : IBoundFunction<OrderLine, NoArgs, string>
    {
        public static bool Ran { get; set; }

        public string Invoke(OrderLine entity, NoArgs args, FunctionContext context)
        {
            Ran = true;
            return entity.ProductName;
        }
    }

    private sealed class LargeLines : ICollectionFunction<OrderLine, NoArgs, IQueryable<OrderLine>>
    {
        public IQueryable<OrderLine> Invoke(IQueryable<OrderLine> entities, NoArgs args, FunctionContext context)
            => entities.Where(l => l.Quantity > 1);
    }

    private sealed class AddressCard : IFunction<NoArgs, Card>
    {
        public Card Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class AddressCollection : IFunction<NoArgs, ICollection<Address>>
    {
        public ICollection<Address> Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class AddressesByCity : IFunction<NoArgs, Dictionary<string, Address>>
    {
        public Dictionary<string, Address> Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class Geocode : IBoundFunction<Address, NoArgs, string>
    {
        public string Invoke(Address entity, NoArgs args, FunctionContext context) => entity.City;
    }

    private sealed class ListAddresses : IFunction<NoArgs, IQueryable<Address>>
    {
        public IQueryable<Address> Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class FirstAddress : IFunction<NoArgs, Address>
    {
        public Address Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class ListLines : IFunction<NoArgs, IQueryable<OrderLine>>
    {
        public IQueryable<OrderLine> Invoke(NoArgs args, FunctionContext context) => throw new NotSupportedException();
    }

    private sealed class CountOrderLines : ICollectionFunction<OrderLine, NoArgs, int>
    {
        public int Invoke(IQueryable<OrderLine> entities, NoArgs args, FunctionContext context) => entities.Count();
    }
}

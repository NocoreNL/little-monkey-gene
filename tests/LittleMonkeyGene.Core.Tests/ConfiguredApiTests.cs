using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Security.Claims;
using LittleMonkeyGene.Core.Tests.Exposure;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// The API configuration applied by the model: <see cref="ConfiguredSalesContext"/> hides <c>Addresses</c> (and with it
/// <c>Customer.Address</c> and <c>OrderLine.ShipTo</c>), makes <c>OrderLines</c> nested-only and hides
/// <c>Order.Customer</c>.
/// </summary>
public sealed class ConfiguredApiTests : IDisposable
{
    // The event id of Log.HiddenPropertyWithoutInsertStep in the core, which is internal to it.
    private const int HiddenPropertyWithoutInsertStepEventId = 7;

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity([new Claim("sub", "user")], "test"));

    private ServiceProvider? _provider;

    public interface ISecured
    {
        int Pin { get; }
    }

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
    public async Task Selected_result_of_a_nested_only_type_is_read_through_its_filters()
    {
        // A result of a nested-only type is read again by key from its set: the tenant filter still hides the other
        // tenant's lines.
        var api = (IApiCaller)Caller;
        var selection = SalesSelections.Lines(
            [SalesSelections.M((OrderLine l) => l.Id)],
            new NavigationSelection("Order", SalesSelections.Orders([SalesSelections.M((Order o) => o.Id)])));
        var call = new OperationCall(api.Model.FindOperation("AllLines", null)!, NoArgs.Value) { Selection = selection };

        var result = await api.InvokeAsync(call, Ct);

        var lines = result.Value.Value.Should().BeAssignableTo<IReadOnlyList<OrderLine>>().Subject;
        lines.Select(l => l.Id).Should().Equal(1, 3);
        lines.Select(l => l.Order.Id).Should().Equal(1, 3);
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
    public void Hiding_a_member_that_is_not_in_the_model_stops_validation()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Label));

        VaultErrors(model).Should().Equal("ConfigureApi hides Vault.Label, which is not a property or navigation in the model.");
    }

    [Fact]
    public void Hide_accepts_a_scalar_property()
    {
        var builder = new ApiModelBuilder().Configure(static r => new ApiConfiguration<VaultContext>(r).Hide<Vault>(v => v.Notes).Hide<Vault>(v => v.Pin));
        var model = Vaults(static api => api.Hide<Vault>(v => v.Notes).Hide<Vault>(v => v.Pin));
        using var context = new VaultContext();

        builder.Configuration.HiddenMembers.Should().Equal(new ConfiguredMember(typeof(Vault), "Notes"), new ConfiguredMember(typeof(Vault), "Pin"));
        model.IsHiddenProperty(typeof(Vault), "Notes").Should().BeTrue();
        model.IsHiddenProperty(typeof(Vault), "Pin").Should().BeTrue();
        model.IsHiddenProperty(typeof(Vault), "Code").Should().BeFalse();
        model.IsHiddenProperty(typeof(Keeper), "Notes").Should().BeFalse();
        model.FindEntity(typeof(Vault)).Should().NotBeNull();
        var validate = () => ApiModelValidator.Validate(model, context.Model);
        validate.Should().NotThrow();
    }

    [Fact]
    public void Hidden_property_is_not_exposed()
    {
        var plain = ExposeVaults(Vaults(static api => api));
        var exposed = ExposeVaults(Vaults(static api => api.Hide<Vault>(v => v.Notes)));

        plain.Find(typeof(Vault))!.Property("Notes").Should().NotBeNull();
        var vault = exposed.Find(typeof(Vault))!;
        vault.Property("Notes").Should().BeNull();
        vault.Properties.Select(p => p.Property.Name).Should().NotContain("Notes").And.Contain("Code");
        exposed.Warnings.Should().NotContain(w => w.Contains("Notes", StringComparison.Ordinal));
        exposed.Warnings.Should().Equal(plain.Warnings);
    }

    [Fact]
    public void Hidden_on_base_is_hidden_on_derived()
    {
        var model = Vaults(static api => api.Hide<Valuable>(v => v.Secret));
        using var context = new VaultContext();

        model.IsHiddenProperty(typeof(Valuable), "Secret").Should().BeTrue();
        model.IsHiddenProperty(typeof(Jewel), "Secret").Should().BeTrue();
        var validate = () => ApiModelValidator.Validate(model, context.Model);
        validate.Should().NotThrow();
        var exposed = ExposeVaults(model);
        exposed.Find(typeof(Valuable))!.Property("Secret").Should().BeNull();
        exposed.Find(typeof(Jewel))!.Property("Secret").Should().BeNull();
        exposed.Find(typeof(Jewel))!.Property("Carats").Should().NotBeNull();
    }

    [Fact]
    public void Hiding_a_base_declared_property_through_a_derived_type_is_an_error()
    {
        var model = Vaults(static api => api.Hide<Jewel>(j => j.Secret));

        VaultErrors(model).Should().Equal("ConfigureApi hides Jewel.Secret, which is declared on Valuable; hide it as Hide<Valuable>.");
    }

    [Fact]
    public void Hiding_a_key_is_an_error()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Id));

        VaultErrors(model).Should().Equal("ConfigureApi hides Vault.Id, which is part of a key; a key cannot be hidden.");
    }

    [Fact]
    public void Hiding_a_foreign_key_property_is_an_error()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.KeeperId));

        VaultErrors(model).Should().Equal("ConfigureApi hides Vault.KeeperId, which is part of a foreign key; a foreign key cannot be hidden.");
    }

    [Fact]
    public void Hiding_a_concurrency_token_is_an_error()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Version));

        VaultErrors(model).Should().Equal("ConfigureApi hides Vault.Version, which is a concurrency token; a concurrency token cannot be hidden.");
    }

    [Fact]
    public void Hiding_an_owned_member_is_an_error()
    {
        var model = Vaults(static api => api.Hide<Lock>(l => l.Combination));

        VaultErrors(model).Should().Equal(
            "ConfigureApi hides Lock.Combination, which is a member of an owned type; hide the owning navigations Keeper.Locker, Vault.Lock instead.");
    }

    [Fact]
    public void Required_hidden_property_without_insert_step_warns()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Pin).Hide<Vault>(v => v.Code));

        var warnings = HiddenPropertyWarnings(model);

        warnings.Should().AllSatisfy(w => w.Level.Should().Be(LogLevel.Warning));
        warnings.Select(w => w.Message).Should().Equal(
            "Hidden property Vault.Code is required and has no database default: an insert through the API stores the default of its type, or fails for a non-nullable reference type, unless an insert step of Vault sets it.",
            "Hidden property Vault.Pin is required and has no database default: an insert through the API stores the default of its type, or fails for a non-nullable reference type, unless an insert step of Vault sets it.");
    }

    [Theory]
    [InlineData("before")]
    [InlineData("around")]
    [InlineData("base before")]
    [InlineData("base around")]
    public void Required_hidden_property_with_an_insert_step_does_not_warn(string step)
    {
        Action<EntityBuilder<Vault>> steps = step switch
        {
            "before" => static v => v.BeforeInsert<VaultStep>(),
            "around" => static v => v.AroundInsert<VaultStep>(),
            "base before" => static v => v.BaseBeforeInsert<ISecured, SecuredStep>(),
            _ => static v => v.BaseAroundInsert<ISecured, SecuredStep>(),
        };
        var model = Vaults(static api => api.Hide<Vault>(v => v.Pin), steps);

        HiddenPropertyWarnings(model).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Defaulted")]
    [InlineData("Stamped")]
    [InlineData("Generated")]
    public void Required_hidden_property_with_a_database_default_does_not_warn(string property)
    {
        Func<ApiConfiguration<VaultContext>, ApiConfiguration<VaultContext>> hide = property switch
        {
            "Defaulted" => static api => api.Hide<Vault>(v => v.Defaulted),
            "Stamped" => static api => api.Hide<Vault>(v => v.Stamped),
            _ => static api => api.Hide<Vault>(v => v.Generated),
        };

        HiddenPropertyWarnings(Vaults(hide)).Should().BeEmpty();
    }

    [Fact]
    public void Required_hidden_property_generated_only_on_update_warns()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Touched));

        HiddenPropertyWarnings(model).Select(w => w.Message).Should().Equal(
            "Hidden property Vault.Touched is required and has no database default: an insert through the API stores the default of its type, or fails for a non-nullable reference type, unless an insert step of Vault sets it.");
    }

    [Fact]
    public void Required_hidden_property_on_a_base_type_warns_for_each_entity_that_inherits_it()
    {
        var model = Vaults(static api => api.Hide<Valuable>(v => v.Secret));

        HiddenPropertyWarnings(model).Select(w => w.Message).Should().Equal(
            "Hidden property Jewel.Secret is required and has no database default: an insert through the API stores the default of its type, or fails for a non-nullable reference type, unless an insert step of Jewel sets it.",
            "Hidden property Valuable.Secret is required and has no database default: an insert through the API stores the default of its type, or fails for a non-nullable reference type, unless an insert step of Valuable sets it.");
    }

    [Fact]
    public void Hidden_property_warning_is_logged_once_per_model()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Pin));
        using var context = new VaultContext();
        using var logs = new RecordingLoggerProvider();
        var logger = logs.CreateLogger("Startup");

        ApiModelValidator.Validate(model, context.Model, logger);
        ApiModelValidator.Validate(model, context.Model, logger);

        logs.Entries.Should().ContainSingle(e => e.EventId.Id == HiddenPropertyWithoutInsertStepEventId);
    }

    [Fact]
    public void Hidden_primary_key_stops_the_exposed_model()
    {
        var expose = () => ExposeVaults(Vaults(static api => api.Hide<Vault>(v => v.Id)));

        expose.Should().Throw<InvalidOperationException>()
            .WithMessage("ConfigureApi hides property 'Id' of entity type Vault, which is part of its key.");
    }

    [Fact]
    public void Nullable_hidden_property_does_not_warn()
    {
        var model = Vaults(static api => api.Hide<Vault>(v => v.Notes));

        HiddenPropertyWarnings(model).Should().BeEmpty();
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
            .Function<AllLines, NoArgs, IReadOnlyList<OrderLine>>("AllLines")
            .Configure(static r => ApiConfiguration.Run<ConfiguredSalesContext>(r)));

    private static ApiModel Vaults(
        Func<ApiConfiguration<VaultContext>, ApiConfiguration<VaultContext>> configure,
        Action<EntityBuilder<Vault>>? vault = null)
        => new ApiModelBuilder()
            .Entity<Keeper>("Keepers", _ => { })
            .Entity<Vault>("Vaults", v => vault?.Invoke(v))
            .Entity<Valuable>("Valuables", _ => { })
            .Entity<Jewel>("Jewels", _ => { })
            .Reference<Vault, Keeper>("Keeper", v => v.Keeper!)
            .Configure(r => configure(new ApiConfiguration<VaultContext>(r)))
            .Build();

    private static IReadOnlyList<string> VaultErrors(ApiModel model)
    {
        using var context = new VaultContext();
        var validate = () => ApiModelValidator.Validate(model, context.Model);
        return validate.Should().Throw<ApiModelValidationException>().Which.Errors;
    }

    private static List<RecordingLoggerProvider.LogEntry> HiddenPropertyWarnings(ApiModel model)
    {
        using var context = new VaultContext();
        using var logs = new RecordingLoggerProvider();
        ApiModelValidator.Validate(model, context.Model, logs.CreateLogger("Startup"));
        return [.. logs.Entries.Where(e => e.EventId.Id == HiddenPropertyWithoutInsertStepEventId)];
    }

    private static ExposedModel<TestProperty, TestNavigation> ExposeVaults(ApiModel model)
    {
        using var context = new VaultContext();
        TestSet[] sets =
        [
            new("Keepers", typeof(Keeper), [new("Id", typeof(int))], []),
            new(
                "Vaults",
                typeof(Vault),
                [
                    new("Id", typeof(int)), new("KeeperId", typeof(int)), new("Code", typeof(string)), new("Pin", typeof(int)),
                    new("Notes", typeof(string)), new("Defaulted", typeof(int)), new("Stamped", typeof(DateTime)),
                    new("Generated", typeof(int)), new("Touched", typeof(int)), new("Version", typeof(int)),
                ],
                [new("Keeper", typeof(Keeper), IsCollection: false)]),
            new("Valuables", typeof(Valuable), [new("Id", typeof(int)), new("Secret", typeof(string))], []),
            new("Jewels", typeof(Jewel), [new("Id", typeof(int)), new("Secret", typeof(string)), new("Carats", typeof(int))], []),
        ];
        return ExposedModelBuilder.Build(context.Model, sets, new TestRules([], []), model.CanNavigate, model);
    }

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
        services.AddScoped<AllLines>();
        services.AddSingleton(Configured());
        services.AddInProcessApi<SalesContext>();
        return services.BuildServiceProvider();
    }

    public sealed record Card(string Name, Address Home);

    public class Keeper
    {
        public int Id { get; set; }

        public Lock? Locker { get; set; }
    }

    public class Vault : ISecured
    {
        public int Id { get; set; }

        public int KeeperId { get; set; }

        public Keeper? Keeper { get; set; }

        public string Code { get; set; } = string.Empty;

        public int Pin { get; set; }

        public string? Notes { get; set; }

        public int Defaulted { get; set; }

        public DateTime Stamped { get; set; }

        public int Generated { get; set; }

        public int Touched { get; set; }

        public int Version { get; set; }

        public Lock? Lock { get; set; }

        [NotMapped]
        public string Label { get; set; } = string.Empty;
    }

    public class Lock
    {
        public string Combination { get; set; } = string.Empty;
    }

    public class Valuable
    {
        public int Id { get; set; }

        public string Secret { get; set; } = string.Empty;
    }

    public class Jewel : Valuable
    {
        public int Carats { get; set; }
    }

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

    // Model only: no query reaches the database, so the provider does not matter.
    private sealed class VaultContext() : DbContext(new DbContextOptionsBuilder<VaultContext>().UseSqlite("DataSource=:memory:").Options)
    {
        public DbSet<Keeper> Keepers => Set<Keeper>();

        public DbSet<Vault> Vaults => Set<Vault>();

        public DbSet<Valuable> Valuables => Set<Valuable>();

        public DbSet<Jewel> Jewels => Set<Jewel>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            // Lock is owned by both a keeper and a vault: one CLR type, two owned entity types.
            modelBuilder.Entity<Keeper>().OwnsOne(k => k.Locker);
            modelBuilder.Entity<Vault>(vault =>
            {
                vault.OwnsOne(v => v.Lock);
                vault.Property(v => v.Version).IsConcurrencyToken();

                // A database default without value generation, which only the default itself reveals.
                vault.Property(v => v.Defaulted).HasDefaultValue(3).ValueGeneratedNever();
                vault.Property(v => v.Stamped).HasDefaultValueSql("CURRENT_TIMESTAMP").ValueGeneratedNever();
                vault.Property(v => v.Generated).ValueGeneratedOnAdd();
                vault.Property(v => v.Touched).ValueGeneratedOnUpdate();
            });
        }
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

    private sealed class VaultStep : IBeforeInsert<Vault>, IAroundInsert<Vault>
    {
        public ValueTask<HookResult> BeforeInsert(Vault item, WriteContext<Vault> context) => HookResult.Continue;

        public ValueTask<HookResult> AroundInsert(Vault item, WriteContext<Vault> context, WriteStep next) => next();
    }

    private sealed class SecuredStep : IBeforeInsert<ISecured>, IAroundInsert<ISecured>
    {
        public ValueTask<HookResult> BeforeInsert(ISecured item, WriteContext<ISecured> context) => HookResult.Continue;

        public ValueTask<HookResult> AroundInsert(ISecured item, WriteContext<ISecured> context, WriteStep next) => next();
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

    private sealed class AllLines : IFunction<NoArgs, IReadOnlyList<OrderLine>>
    {
        public IReadOnlyList<OrderLine> Invoke(NoArgs args, FunctionContext context)
            => [.. Enumerable.Range(1, 4).Select(id => new OrderLine { Id = id })];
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

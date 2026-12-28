using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using Microsoft.OData.Edm.Validation;
using Microsoft.OData.Edm.Vocabularies;

namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// A parameterless unbound function, which the service document lists.
/// </summary>
public sealed class Total : IFunction<NoArgs, int>
{
    public int Invoke(NoArgs args, FunctionContext context) => 0;
}

public sealed record AboveArgs(double Price);

/// <summary>
/// An unbound function with a parameter, which the service document does not list.
/// </summary>
public sealed class Above : IFunction<AboveArgs, int>
{
    public int Invoke(AboveArgs args, FunctionContext context) => 0;
}

/// <summary>
/// An unbound action, which the service document never lists; also registered under the name of an entity type.
/// </summary>
public sealed class Touch : IAction<NoArgs, NoResult>
{
    public ValueTask<ApiResult<NoResult>> InvokeAsync(NoArgs args, ActionContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<ApiResult<NoResult>>(NoResult.Value);
}

/// <summary>
/// An unbound function whose result is a nullable reference.
/// </summary>
public sealed class Nickname : IFunction<NoArgs, string?>
{
    public string? Invoke(NoArgs args, FunctionContext context) => null;
}

public sealed class OperationMetadataTests
{
    private const string Namespace = "LittleMonkeyGene.Samples.Shop";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Metadata_lists_the_sample_operations()
    {
        var model = await SampleModelAsync();

        var cheap = model.FindDeclaredOperations($"{Namespace}.CheapProducts").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmFunction>().Which;
        cheap.IsBound.Should().BeFalse();
        cheap.IsComposable.Should().BeTrue();
        cheap.ReturnType.FullName().Should().Be($"Collection({Namespace}.Product)");
        cheap.Parameters.Should().ContainSingle().Which.Name.Should().Be("maxPrice");
        cheap.Parameters.ElementAt(0).Type.FullName().Should().Be("Edm.Double");
        cheap.Parameters.ElementAt(0).Type.IsNullable.Should().BeFalse();
        var cheapImport = model.EntityContainer.FindOperationImports("CheapProducts").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmFunctionImport>().Which;
        cheapImport.Function.Should().BeSameAs(cheap);
        cheapImport.TryGetStaticEntitySet(model, out var cheapSet).Should().BeTrue();
        cheapSet.Name.Should().Be("Products");

        var discontinue = model.FindDeclaredOperations($"{Namespace}.Discontinue").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmAction>().Which;
        discontinue.IsBound.Should().BeTrue();
        discontinue.Parameters.Select(p => p.Name).Should().Equal("bindingParameter", "reason");
        discontinue.Parameters.ElementAt(0).Type.FullName().Should().Be($"{Namespace}.Product");
        discontinue.Parameters.ElementAt(1).Type.FullName().Should().Be("Edm.String");
        discontinue.EntitySetPath.PathSegments.Should().Equal("bindingParameter");
        discontinue.ReturnType.FullName().Should().Be($"{Namespace}.Product");
        discontinue.ReturnType.IsNullable.Should().BeTrue();
        model.EntityContainer.FindOperationImports("Discontinue").Should().BeEmpty();

        var archive = model.FindDeclaredOperations($"{Namespace}.ArchiveDiscontinued").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmAction>().Which;
        archive.IsBound.Should().BeTrue();
        archive.Parameters.Should().ContainSingle().Which.Name.Should().Be("bindingParameter");
        archive.Parameters.ElementAt(0).Type.FullName().Should().Be($"Collection({Namespace}.Product)");
        archive.ReturnType.FullName().Should().Be("Edm.Int32");
        archive.EntitySetPath.Should().BeNull();

        var summary = model.FindDeclaredOperations($"{Namespace}.CategorySummary").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmFunction>().Which;
        summary.IsBound.Should().BeTrue();
        summary.IsComposable.Should().BeFalse();
        summary.Parameters.ElementAt(0).Type.FullName().Should().Be($"{Namespace}.Category");
        summary.ReturnType.IsNullable.Should().BeFalse("CategorySummary returns a non-nullable CategoryStats");
        var stats = summary.ReturnType.Definition.Should().BeAssignableTo<IEdmComplexType>().Which;
        stats.FullName().Should().Be($"{Namespace}.CategoryStats");
        stats.DeclaredProperties.Select(p => (p.Name, p.Type.FullName(), p.Type.IsNullable))
            .Should().Equal(("Products", "Edm.Int32", false), ("AveragePrice", "Edm.Double", false));

        var priceCount = model.FindDeclaredOperations($"{Namespace}.PriceCount").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmFunction>().Which;
        priceCount.IsComposable.Should().BeFalse();
        priceCount.ReturnType.FullName().Should().Be("Edm.Int32");
        model.EntityContainer.FindOperationImports("PriceCount").Should().ContainSingle().Which.EntitySet.Should().BeNull();

        var restock = model.FindDeclaredOperations($"{Namespace}.RestockAll").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmAction>().Which;
        restock.ReturnType.Should().BeNull();
        model.EntityContainer.FindOperationImports("RestockAll").Should().ContainSingle().Which.Should().BeAssignableTo<IEdmActionImport>();
    }

    [Fact]
    public async Task Metadata_validates()
    {
        var model = await SampleModelAsync();

        model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public async Task Default_namespace_is_annotated()
    {
        await using var shop = await ShopFactory.StartAsync();

        using var response = await shop.Client().GetAsync("/odata/$metadata", Ct);
        response.Headers.GetValues("OData-Version").Should().Equal("4.0");
        var csdl = XDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        var schema = csdl.Descendants(edm + "Schema").Should().ContainSingle().Which;
        ((string?)schema.Attribute("Namespace")).Should().Be(Namespace);
        var annotation = schema.Elements(edm + "Annotation").Should().ContainSingle().Which;
        ((string?)annotation.Attribute("Term")).Should().Be("Org.OData.Core.V1.DefaultNamespace");
        ((string?)annotation.Attribute("Bool")).Should().Be("true");
    }

    [Fact]
    public async Task Every_set_states_its_capabilities()
    {
        var model = await SampleModelAsync();

        var sets = model.EntityContainer.EntitySets().ToList();
        sets.Select(s => s.Name).Should().BeEquivalentTo("Categories", "Products", "Suppliers", "StockLevels");
        foreach (var set in sets)
        {
            // StockLevels is nested-only: a path cannot start at it, and it is reached through Product.StockLevels alone,
            // where writes are refused.
            var writable = set.Name != "StockLevels";
            Capabilities.Record(model, set, "SearchRestrictions").Should().Equal(("Searchable", false));
            Capabilities.Record(model, set, "FilterRestrictions").Should().Equal(("Filterable", true));
            Capabilities.Record(model, set, "SortRestrictions").Should().Equal(("Sortable", true));
            Capabilities.Tag(model, set, "TopSupported").Should().BeTrue();
            Capabilities.Tag(model, set, "SkipSupported").Should().BeTrue();
            Capabilities.Record(model, set, "CountRestrictions").Should().Equal(("Countable", true));
            Capabilities.Record(model, set, "ExpandRestrictions").Should().Equal(
                [("Expandable", set.EntityType.NavigationProperties().Any())],
                "a set without navigations, Suppliers and StockLevels, has nothing to expand");
            Capabilities.Record(model, set, "SelectSupport").Should().Equal(("Supported", true));
            Capabilities.Record(model, set, "InsertRestrictions").Should().Equal(("Insertable", writable));
            Capabilities.Record(model, set, "UpdateRestrictions").Should().Equal(("Updatable", writable));
            Capabilities.Record(model, set, "DeleteRestrictions").Should().Equal(("Deletable", writable));
            Capabilities.Optional(model, set, "ReadRestrictions").Should().Equal(writable ? [] : [("Readable", false)]);

            var navigations = set.EntityType.NavigationProperties().Select(n => n.Name).ToList();
            var restricted = Capabilities.NavigationRestrictions(model, set);
            restricted.Select(r => r.Navigation).Should().BeEquivalentTo(navigations, $"every navigation of {set.Name} refuses writes");
            restricted.Should().AllSatisfy(r => r.Writes.Should().Equal(("Insertable", false), ("Updatable", false), ("Deletable", false)));
        }

        model.Validate(out var errors).Should().BeTrue(string.Join("; ", errors));
    }

    [Fact]
    public async Task Navigations_the_expansion_refuses_are_not_expandable()
    {
        await using var host = await SalesHost.StartAsync();
        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);
        using var reader = XmlReader.Create(new StringReader(metadata));
        CsdlReader.TryParse(reader, out var model, out var errors).Should().BeTrue(string.Join("; ", errors ?? []));

        // Badges, Coupons and Coupon.Customer cannot be projected; a gizmo has no parameterless constructor, and a stamp's
        // key no setter to project into.
        var (expandable, refused) = Capabilities.Expand(model, model.EntityContainer.FindEntitySet("Customers"));
        expandable.Should().BeTrue();
        refused.Should().BeEquivalentTo("Badges", "Coupons", "Gizmos", "Stamps");

        // Customer is a coupon's only navigation, so no $expand of coupons is served at all.
        Capabilities.Expand(model, model.EntityContainer.FindEntitySet("Coupons")).Should().Match<(bool Expandable, IReadOnlyList<string> NonExpandable)>(e => !e.Expandable && e.NonExpandable.Count == 0);
        Capabilities.Expand(model, model.EntityContainer.FindEntitySet("Stamps")).Expandable.Should().BeFalse();
        Capabilities.Expand(model, model.EntityContainer.FindEntitySet("Gizmos")).Expandable.Should().BeFalse();
        Capabilities.Expand(model, model.EntityContainer.FindEntitySet("Orders")).Should().Match<(bool Expandable, IReadOnlyList<string> NonExpandable)>(e => e.Expandable && e.NonExpandable.Count == 0);
    }

    [Fact]
    public async Task Service_document_lists_parameterless_function_imports_only()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Function<Total, NoArgs, int>("Total").Function<Above, AboveArgs, int>("Above").Action<Touch, NoArgs, NoResult>("Touch"),
            operations:
            [
                new OperationEntry<NoArgs>("Total", typeof(Total), null, [], [], false, _ => NoArgs.Value),
                new OperationEntry<AboveArgs>(
                    "Above",
                    typeof(Above),
                    null,
                    [new ParameterEntry("Price", typeof(double), false, false, null)],
                    [],
                    false,
                    v => new AboveArgs((double)v["Price"]!)),
                new OperationEntry<NoArgs>("Touch", typeof(Touch), null, [], [], false, _ => NoArgs.Value),
            ]);

        using var json = JsonDocument.Parse(await host.Client.GetStringAsync("/odata/", Ct));

        json.RootElement.GetProperty("value").EnumerateArray()
            .Select(e => (e.GetProperty("name").GetString(), e.GetProperty("kind").GetString()))
            .Should().BeEquivalentTo([("Categories", "EntitySet"), ("Products", "EntitySet"), ("Total", "FunctionImport")]);
    }

    [Fact]
    public async Task Operation_named_like_a_type_stops_startup()
    {
        var start = () => ODataTestHost.StartAsync(
            model: m => m.Action<Touch, NoArgs, NoResult>("Product"),
            operations: [new OperationEntry<NoArgs>("Product", typeof(Touch), null, [], [], false, _ => NoArgs.Value)]);

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("The operation Product (Touch) has the name of the type Product in the OData model;*");
    }

    [Fact]
    public async Task Operation_without_a_table_entry_is_left_out_with_a_warning()
    {
        await using var host = await ODataTestHost.StartAsync(model: m => m.Function<Total, NoArgs, int>("Total"), operations: []);

        var metadata = await host.Client.GetStringAsync("/odata/$metadata", Ct);

        metadata.Should().NotContain("Total");
        host.Logs.Entries.Should().Contain(e => e.Message == "OData model of ShopContext: Operation Total has no entry in the operation table; it is left out.");
    }

    [Fact]
    public async Task Value_result_nullability_follows_the_table()
    {
        await using var host = await ODataTestHost.StartAsync(
            model: m => m.Function<Nickname, NoArgs, string?>("Nickname").Function<Total, NoArgs, int>("Total"),
            operations:
            [
                new OperationEntry<NoArgs>("Nickname", typeof(Nickname), null, [], [], true, _ => NoArgs.Value),
                new OperationEntry<NoArgs>("Total", typeof(Total), null, [], [], false, _ => NoArgs.Value),
            ]);

        var csdl = XDocument.Parse(await host.Client.GetStringAsync("/odata/$metadata", Ct));

        XNamespace edm = "http://docs.oasis-open.org/odata/ns/edm";
        string? Nullable(string function)
            => (string?)csdl.Descendants(edm + "Function").Single(f => (string?)f.Attribute("Name") == function)
                .Element(edm + "ReturnType")!.Attribute("Nullable");

        // CSDL's default is true, which the EDM library leaves out.
        (Nullable("Nickname") ?? "true").Should().Be("true");
        Nullable("Total").Should().Be("false");
    }

    private static async Task<IEdmModel> SampleModelAsync()
    {
        await using var shop = await ShopFactory.StartAsync();
        var metadata = await shop.Client().GetStringAsync("/odata/$metadata", Ct);
        using var reader = XmlReader.Create(new StringReader(metadata));
        CsdlReader.TryParse(reader, out var model, out var errors).Should().BeTrue(string.Join("; ", errors ?? []));
        return model;
    }
}

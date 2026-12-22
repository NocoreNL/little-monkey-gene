using System.Xml;
using LittleMonkeyGene.OData.Tests.Http;
using LittleMonkeyGene.Testing.Hosting;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using Microsoft.OpenApi.OData;

namespace LittleMonkeyGene.OData.Tests.OpenApi;

public sealed class ConverterTests
{
    [Fact]
    public void Converts_a_code_built_model()
    {
        var model = new EdmModel();
        var address = new EdmComplexType("Shop", "Address");
        address.AddStructuralProperty("City", EdmPrimitiveTypeKind.String);
        model.AddElement(address);

        var product = new EdmEntityType("Shop", "Product");
        product.AddKeys(product.AddStructuralProperty("Id", EdmPrimitiveTypeKind.Int32, isNullable: false));
        product.AddStructuralProperty("Address", new EdmComplexTypeReference(address, isNullable: true));
        model.AddElement(product);

        var mark = new EdmAction("Shop", "Mark", returnType: null, isBound: true, entitySetPathExpression: null);
        mark.AddParameter("bindingParameter", new EdmEntityTypeReference(product, isNullable: false));
        model.AddElement(mark);

        var container = new EdmEntityContainer("Shop", "Container");
        container.AddEntitySet("Products", product);
        model.AddElement(container);

        var document = model.ConvertToOpenApi(new OpenApiConvertSettings { EnableUnqualifiedCall = true, IncludeAssemblyInfo = false });

        document.Paths.Should().ContainKey("/Products({Id})/Mark");
        document.Components!.Schemas.Should().ContainKey("Shop.Address");
    }

    [Fact]
    public async Task Nested_only_set_is_read_through_navigations_only()
    {
        await using var shop = await ShopFactory.StartAsync();
        var metadata = await shop.Client().GetStringAsync("/odata/$metadata", TestContext.Current.CancellationToken);
        using var reader = XmlReader.Create(new StringReader(metadata));
        CsdlReader.TryParse(reader, out var model, out var errors).Should().BeTrue(string.Join("; ", errors ?? []));

        var document = model.ConvertToOpenApi(new OpenApiConvertSettings { EnableUnqualifiedCall = true, IncludeAssemblyInfo = false });

        // ReadRestrictions/Readable false on StockLevels drops its own paths, but not the navigation paths into it,
        // which the service serves.
        IEnumerable<HttpMethod> Methods(string path) => document.Paths[path].Operations!.Keys;
        Methods("/Products({Id})/StockLevels").Should().Equal(HttpMethod.Get);
        Methods("/Products({Id})/StockLevels(ProductId={ProductId},Warehouse={Warehouse})").Should().Equal(HttpMethod.Get);
        Methods("/Products({Id})/StockLevels/$count").Should().Equal(HttpMethod.Get);
        document.Paths.Keys.Should().NotContain(["/StockLevels", "/StockLevels(ProductId={ProductId},Warehouse={Warehouse})"]);

        // The converter does not read Readable for a set's $count path, so the raw document still has it; the
        // service answers it 404, and the OpenAPI document's post-processing removes it.
        document.Paths.Keys.Should().Contain("/StockLevels/$count");

        // Writes through a navigation are refused, and the converter generates no $ref paths unless Referenceable says so.
        Methods("/Products({Id})/Category").Should().Equal(HttpMethod.Get);
        document.Paths.Keys.Should().NotContain(k => k.Contains("$ref", StringComparison.Ordinal));
    }
}

using Microsoft.OData.Edm;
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
}

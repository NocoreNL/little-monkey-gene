namespace LittleMonkeyGene.OData.Tests.Http;

public sealed class OpenApiTests
{
    [Fact(Skip = "Microsoft.OpenApi.OData 3.2.1 fails on Edm 9: see docs/spike-1-findings.md")]
    public void Serves_an_openapi_document()
    {
        // Dropped from the spike: the OpenAPI endpoint returns when a Microsoft.OpenApi.OData release is built against Edm 9.
    }
}

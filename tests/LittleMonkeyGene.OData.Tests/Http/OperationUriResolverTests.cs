namespace LittleMonkeyGene.OData.Tests.Http;

/// <summary>
/// Pins the settings of <see cref="OperationUriResolver"/> that the query-option rules rely on.
/// </summary>
public sealed class OperationUriResolverTests
{
    [Fact]
    public void Names_without_a_dollar_are_not_mapped_to_system_options()
        => new OperationUriResolver().EnableNoDollarQueryOptions.Should().BeFalse();
}

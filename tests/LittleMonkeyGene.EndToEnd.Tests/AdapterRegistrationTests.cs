using Microsoft.Extensions.DependencyInjection;

namespace LittleMonkeyGene.EndToEnd.Tests;

/// <summary>
/// The generated adapter registrations bring the API with them, so a host's own call to the API registration is
/// redundant and harmless.
/// </summary>
public sealed class AdapterRegistrationTests
{
    [Fact]
    public void Calling_the_api_registration_before_the_adapter_registration_changes_nothing()
    {
        var once = new ServiceCollection();
        once.AddShopContextOData();
        var twice = new ServiceCollection();
        twice.AddShopContextApi();
        twice.AddShopContextOData();

        twice.Select(d => (d.ServiceType, d.Lifetime)).Should().BeEquivalentTo(once.Select(d => (d.ServiceType, d.Lifetime)));
    }

    [Fact]
    public void Calling_the_api_registration_before_the_graphql_registration_changes_nothing()
    {
        var once = new ServiceCollection();
        once.AddShopContextGraphQL();
        var twice = new ServiceCollection();
        twice.AddShopContextApi();
        twice.AddShopContextGraphQL();

        twice.Select(d => (d.ServiceType, d.Lifetime)).Should().BeEquivalentTo(once.Select(d => (d.ServiceType, d.Lifetime)));
    }
}

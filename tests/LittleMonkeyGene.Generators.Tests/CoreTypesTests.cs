using Microsoft.CodeAnalysis;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// The name-based recognition of the core library's types, of marked contexts and of EF Core's <c>DbSet</c>.
/// </summary>
public class CoreTypesTests
{
    private const string Source = """
        namespace Other
        {
            public class ApiCaller<T> { }
            public class DbSet<T> { }
        }

        namespace Nested.LittleMonkeyGene
        {
            public class ApiCaller<T> { }
        }

        namespace Shop
        {
            public class Product { public int Id { get; set; } }

            public abstract class ProductSet : DbSet<Product> { }

            [ApiContext]
            public class ShopContext : DbContext
            {
                public DbSet<Product> Products => Set<Product>();
                public ProductSet Derived => null!;
                public Other.DbSet<Product> Lookalike => null!;
                public ApiCaller<ShopContext> Caller => null!;
                public Other.ApiCaller<ShopContext> OtherCaller => null!;
                public Nested.LittleMonkeyGene.ApiCaller<ShopContext> NestedCaller => null!;
            }

            public class PlainContext : DbContext { }
        }

        """;

    [Theory]
    [InlineData("Caller", true)]
    [InlineData("OtherCaller", false)]
    [InlineData("NestedCaller", false)]
    public void IsCore_matches_a_type_of_the_core_namespace_by_name(string property, bool expected)
        => CoreTypes.IsCore(PropertyType(property), KnownNames.ApiCaller).Should().Be(expected);

    [Fact]
    public void IsCore_is_false_for_no_type_or_another_name()
    {
        CoreTypes.IsCore(null, KnownNames.ApiCaller).Should().BeFalse();
        CoreTypes.IsCore(PropertyType("Caller"), KnownNames.ApiQuery).Should().BeFalse();
    }

    [Theory]
    [InlineData("Shop.ShopContext", true)]
    [InlineData("Shop.PlainContext", false)]
    public void IsApiContext_matches_a_class_marked_ApiContext(string type, bool expected)
        => CoreTypes.IsApiContext(Type(type)).Should().Be(expected);

    [Theory]
    [InlineData("Products", true)]
    [InlineData("Derived", false)]
    [InlineData("Lookalike", false)]
    public void IsDbSet_matches_EF_Core_DbSet_exactly(string property, bool expected)
        => CoreTypes.IsDbSet(PropertyType(property)).Should().Be(expected);

    private static INamedTypeSymbol Type(string metadataName)
    {
        var compilation = Compile(Source);
        compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error)
            .Should().BeEmpty();
        return compilation.GetTypeByMetadataName(metadataName)!;
    }

    private static ITypeSymbol PropertyType(string property)
        => Type("Shop.ShopContext").GetMembers(property).OfType<IPropertySymbol>().Single().Type;
}

using AwesomeAssertions;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// <see cref="GeneratedNames"/> follows the generator's naming rule, so that messages name the method that exists.
/// </summary>
public class GeneratedNamesTests
{
    [Fact]
    public void A_top_level_type_is_named_by_its_name() => GeneratedNames.Of(typeof(GeneratedNamesTests)).Should().Be("GeneratedNamesTests");

    [Fact]
    public void A_nested_type_is_prefixed_by_the_types_it_is_nested_in() => GeneratedNames.Of(typeof(Outer.Inner.Db)).Should().Be("GeneratedNamesTests_Outer_Inner_Db");

    private static class Outer
    {
        public static class Inner
        {
            public sealed class Db;
        }
    }
}

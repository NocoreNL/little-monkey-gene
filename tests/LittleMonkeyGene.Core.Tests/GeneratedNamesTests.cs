using AwesomeAssertions;

#pragma warning disable SA1403 // A context in the global namespace needs a declaration outside the test's namespace.
namespace LittleMonkeyGene.Core.Tests
{
    /// <summary>
    /// <see cref="GeneratedNames"/> follows the generator's naming rule, so that messages name the method that exists.
    /// </summary>
    public class GeneratedNamesTests
    {
        [Fact]
        public void A_top_level_type_is_named_by_its_name() => GeneratedNames.Of(typeof(GeneratedNamesTests)).Should().Be("GeneratedNamesTests");

        [Fact]
        public void A_nested_type_is_prefixed_by_the_types_it_is_nested_in() => GeneratedNames.Of(typeof(Outer.Inner.Db)).Should().Be("GeneratedNamesTests_Outer_Inner_Db");

        // Qualified: the generated name with the context's namespace.
        [Fact]
        public void Qualified_names_a_top_level_context_with_its_namespace() => GeneratedNames.Qualified(typeof(GeneratedNamesTests)).Should().Be("LittleMonkeyGene.Core.Tests.GeneratedNamesTests");

        [Fact]
        public void Qualified_names_a_nested_context_by_its_generated_name_with_its_namespace() => GeneratedNames.Qualified(typeof(Outer.Inner.Db)).Should().Be("LittleMonkeyGene.Core.Tests.GeneratedNamesTests_Outer_Inner_Db");

        [Fact]
        public void Qualified_names_a_context_in_the_global_namespace_by_its_generated_name() => GeneratedNames.Qualified(typeof(GlobalDb)).Should().Be("GlobalDb");

        private static class Outer
        {
            public static class Inner
            {
                public sealed class Db;
            }
        }
    }
}
#pragma warning restore SA1403

/// <summary>
/// A context type in the global namespace, for <see cref="LittleMonkeyGene.Core.Tests.GeneratedNamesTests"/>.
/// </summary>
#pragma warning disable CA1050 // Declared in the global namespace on purpose.
public sealed class GlobalDb;
#pragma warning restore CA1050

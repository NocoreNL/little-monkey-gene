using Microsoft.CodeAnalysis;
using static LittleMonkeyGene.Generators.Tests.GeneratorHarness;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// The cheap bool form of the operation type check against the diagnostic-building one.
/// </summary>
public class OperationTypeCheckerTests
{
    private const string Types = "namespace Shop { using System.Linq; "
        + "public sealed record Leaf(int Count, Product Product); public sealed record Mid(string Name, Leaf Leaf); public sealed record Top(string Name, Mid Mid); "
        + "public sealed class WithField { public int Count { get; set; } public int Extra; } "
        + "public sealed record Okay(string Name, int Count); public sealed record Nested(string Name, Okay Inner); "
        + "public sealed record Generic(List<Product> Products); "
        + "public sealed record WithUri(System.Uri Address); "
        + "[System.Flags] public enum Mode { A = 1, B = 2 } public enum Plain { A, B } public sealed record WithFlags(Mode Mode); public sealed record WithPlain(Plain Mode); "
        + "public sealed record Unusable(int Count) { } public sealed class NoBuilder { public int Count { get; set; } public NoBuilder(string other) { } } ";

    public static TheoryData<string, string, bool> Cases => new()
    {
        { "NoArgs", "Product", true },
        { "NoArgs", "int", true },
        { "NoArgs", "Nested", true },
        { "Okay", "WithPlain", true },
        { "NoArgs", "Top", false },
        { "Top", "int", false },
        { "NoArgs", "WithField", false },
        { "NoArgs", "List<Product>", false },
        { "NoArgs", "Generic", false },
        { "NoArgs", "System.Uri", false },
        { "NoArgs", "WithFlags", false },
        { "NoArgs", "IQueryable<Okay>", false },
        { "NoBuilder", "int", false },
        { "Okay", "Mid", false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Passes_agrees_with_Check(string args, string result, bool expected)
    {
        var source = Model + Types
            + $"public sealed class Op : IFunction<{args}, {result}> {{ public {result} Invoke({args} args, FunctionContext context) => default!; }} }}";
        var compilation = Compile(source);
        var operation = compilation.GetTypeByMetadataName("Shop.Op")!;
        var (_, implemented) = operation.OperationInterfaces().Single();
        var entities = EntityHierarchy.For(compilation);

        var passes = OperationTypeChecker.Passes(operation, implemented, isFunction: true, entities);
        var diagnostics = OperationTypeChecker.Check(operation, implemented, isFunction: true, entities);

        passes.Should().Be(diagnostics.Count == 0);
        passes.Should().Be(expected);
    }
}

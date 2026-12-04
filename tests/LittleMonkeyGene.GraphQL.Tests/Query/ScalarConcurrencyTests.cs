using HotChocolate.Language;

namespace LittleMonkeyGene.GraphQL.Tests.Query;

/// <summary>
/// The scalar instances of <see cref="GraphQLScalars"/> are shared by every request; these tests coerce literals of
/// every supported scalar through them from many tasks at once, as parallel requests do.
/// </summary>
public sealed class ScalarConcurrencyTests
{
    private const int Tasks = 32;
    private const int Rounds = 200;

    // Several values per type, so that state leaking between calls would show as a wrong value.
    private static readonly Dictionary<Type, object[]> Values = new()
    {
        [typeof(int)] = [0, 1, -42, int.MaxValue, int.MinValue],
        [typeof(long)] = [0L, 5_000_000_003L, long.MinValue, long.MaxValue],
        [typeof(short)] = [(short)0, (short)-7, short.MaxValue],
        [typeof(byte)] = [(byte)0, (byte)203, byte.MaxValue],
        [typeof(decimal)] = [0m, 10.03m, -79228162514264337593543950335m, 0.0000000001m],
        [typeof(double)] = [0d, 3.5d, -1.25e300d, double.Epsilon],
        [typeof(float)] = [0f, 0.5f, -3.25f, float.MaxValue],
        [typeof(bool)] = [true, false],
        [typeof(string)] = [string.Empty, "t3", "naïve ✓", new string('x', 300)],
        [typeof(Guid)] = [Guid.Empty, Guid.Parse("00000000-0000-0000-0000-000000000003"), Guid.Parse("d6c2b1aa-7c55-4f0e-9a31-3b2f6b0f9e11")],
        [typeof(DateTimeOffset)] =
        [
            new DateTimeOffset(2026, 12, 4, 10, 3, 0, TimeSpan.FromHours(1)),
            new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2030, 6, 30, 23, 59, 59, TimeSpan.FromHours(-7)),
        ],
        [typeof(DateOnly)] = [new DateOnly(2026, 12, 7), new DateOnly(1, 1, 1), new DateOnly(9999, 12, 31)],
        [typeof(TimeOnly)] = [new TimeOnly(10, 3), new TimeOnly(0, 0), new TimeOnly(23, 59, 59)],
        [typeof(TimeSpan)] = [TimeSpan.FromHours(3), TimeSpan.Zero, TimeSpan.FromMinutes(-90)],
        [typeof(byte[])] = [new byte[] { 3, 3 }, Array.Empty<byte>(), new byte[] { 0, 255, 128 }],
    };

    [Fact]
    public void Every_supported_scalar_has_test_values()
    {
        foreach (var type in Values.Keys)
        {
            GraphQLScalars.Of(type).Should().NotBeNull(type.Name);
        }

        GraphQLScalars.Names.Should().OnlyContain(n => Values.Keys.Any(t => GraphQLScalars.Of(t)!.Name == n));
    }

    [Fact]
    public async Task Literals_of_every_scalar_coerce_correctly_from_many_tasks_at_once()
    {
        // The expected literal and value of each case, computed on one thread first.
        var cases = Values
            .SelectMany(pair => pair.Value.Select(value => (Scalar: GraphQLScalars.Of(pair.Key)!, Value: value)))
            .Select(c => (c.Scalar, c.Value, Literal: c.Scalar.Literals.ValueToLiteral(Runtime(c.Scalar, c.Value))))
            .ToList();
        foreach (var (scalar, value, literal) in cases)
        {
            Same(scalar, value, scalar.Literals.CoerceInputLiteral(literal)).Should().BeTrue($"{scalar.Name} {literal} round-trips on one thread");
        }

        using var start = new Barrier(Tasks);
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();

        // Dedicated threads: every worker blocks on the barrier, which would starve a small thread pool.
        var workers = Enumerable.Range(0, Tasks).Select(t => Task.Factory.StartNew(
            () =>
            {
                start.SignalAndWait(TestContext.Current.CancellationToken);
                for (var round = 0; round < Rounds; round++)
                {
                    // Every task walks the cases from its own offset, so different scalars and values interleave.
                    for (var i = 0; i < cases.Count; i++)
                    {
                        var (scalar, value, literal) = cases[(i + t + round) % cases.Count];
                        var written = scalar.Literals.ValueToLiteral(Runtime(scalar, value));
                        var read = scalar.Literals.CoerceInputLiteral(ParseLiteral(literal.ToString()));
                        if (!SyntaxComparer.BySyntax.Equals(written, literal) || !Same(scalar, value, read))
                        {
                            failures.Add($"{scalar.Name}: {value} wrote {written}, read {read}");
                        }
                    }
                }
            },
            TestContext.Current.CancellationToken,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default));

        await Task.WhenAll(workers);

        failures.Should().BeEmpty();
    }

    // The cursor codec and the input readers hand Hot Chocolate the scalar's runtime type: a float travels as a double.
    private static object Runtime(GraphQLScalars.Scalar scalar, object value)
        => scalar.Literals.RuntimeType.IsInstanceOfType(value)
            ? value
            : Convert.ChangeType(value, scalar.Literals.RuntimeType, System.Globalization.CultureInfo.InvariantCulture);

    private static IValueNode ParseLiteral(string text) => Utf8GraphQLParser.Syntax.ParseValueLiteral(text, constant: true);

    private static bool Same(GraphQLScalars.Scalar scalar, object expected, object? actual)
        => actual is byte[] bytes
            ? bytes.SequenceEqual((byte[])expected)
            : Equals(Runtime(scalar, expected), actual);
}

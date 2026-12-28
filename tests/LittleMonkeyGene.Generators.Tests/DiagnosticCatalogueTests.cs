using System.Reflection;
using LittleMonkeyGene.Generators.Analyzers;
using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// Every diagnostic descriptor against the analyzer release files (AnalyzerReleases.Shipped.md and
/// AnalyzerReleases.Unshipped.md, embedded from the generator project): its id, title, category and severity are what
/// the releases promise, it is on by default and it has a message. A rule is in exactly one of the two files. The behaviour tests compare reported ids with the descriptors themselves, so without this a changed
/// id, title or severity would go unnoticed.
/// </summary>
public class DiagnosticCatalogueTests
{
    private static readonly DiagnosticDescriptor[] Descriptors = typeof(DiagnosticDescriptors)
        .GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        .Where(static f => f.FieldType == typeof(DiagnosticDescriptor))
        .Select(static f => (DiagnosticDescriptor)f.GetValue(null)!)
        .ToArray();

    public static TheoryData<string> Ids => [.. Descriptors.Select(static d => d.Id)];

    [Fact]
    public void Every_released_rule_has_exactly_one_descriptor_and_every_descriptor_is_released()
    {
        var shipped = Rules("AnalyzerReleases.Shipped.md");
        var unshipped = Rules("AnalyzerReleases.Unshipped.md");

        Descriptors.Should().NotBeEmpty();
        Descriptors.Select(static d => d.Id).Should().OnlyHaveUniqueItems();
        shipped.Keys.Intersect(unshipped.Keys, StringComparer.Ordinal).Should().BeEmpty();
        Descriptors.Select(static d => d.Id).Should().BeEquivalentTo(shipped.Keys.Concat(unshipped.Keys));
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Descriptor_matches_the_release_files(string id)
    {
        var descriptor = Descriptors.Single(d => d.Id == id);
        var shipped = ReleasedRules()[id];

        descriptor.Id.Should().MatchRegex("^LMG[0-9]{3}$");
        descriptor.Category.Should().Be(shipped.Category);
        descriptor.DefaultSeverity.Should().Be(shipped.Severity);
        descriptor.Title.ToString().Should().Be(shipped.Title);
        descriptor.IsEnabledByDefault.Should().BeTrue();
        descriptor.MessageFormat.ToString().Should().NotBeNullOrWhiteSpace();
    }

    // The rules of both release files; an id in both is refused by the test above, and here the unshipped row wins.
    private static Dictionary<string, (string Category, DiagnosticSeverity Severity, string Title)> ReleasedRules()
    {
        var rules = Rules("AnalyzerReleases.Shipped.md");
        foreach (var (id, rule) in Rules("AnalyzerReleases.Unshipped.md"))
        {
            rules[id] = rule;
        }

        return rules;
    }

    private static Dictionary<string, (string Category, DiagnosticSeverity Severity, string Title)> Rules(string file)
    {
        using var stream = typeof(DiagnosticCatalogueTests).Assembly.GetManifestResourceStream(file)
            ?? throw new InvalidOperationException($"{file} is not embedded in the test assembly.");
        using var reader = new StreamReader(stream);
        var rules = new Dictionary<string, (string, DiagnosticSeverity, string)>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var cells = line.Split('|', StringSplitOptions.TrimEntries);
            if (cells.Length == 4 && cells[0].StartsWith("LMG", StringComparison.Ordinal))
            {
                rules.Add(cells[0], (cells[1], Enum.Parse<DiagnosticSeverity>(cells[2]), cells[3]));
            }
        }

        return rules;
    }
}

using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public sealed class EntityTableTests
{
    private enum Color
    {
        Red,
    }

    [Fact]
    public void Sets_are_built_once()
    {
        var calls = 0;
        var table = new EntityTable<DbContext>(() =>
        {
            calls++;
            return [];
        });

        _ = table.Sets;
        _ = table.Sets;

        calls.Should().Be(1);
    }

    [Fact]
    public void A_visitor_closes_every_entry()
    {
        var entry = ParentEntry(
            [
                new PropertyEntry<Parent, int>("Id", p => p.Id, p => p.Id, (p, v) => p.Id = v),
                new PropertyEntry<Parent, decimal?>("Price", p => p.Price, p => p.Price, null),
                new PropertyEntry<Parent, Color>("Color", p => p.Color, p => p.Color, (p, v) => p.Color = v),
            ],
            [
                new ReferenceEntry<Parent, Child>("Owner", p => p.Owner, p => p.Owner),
                new CollectionEntry<Parent, Child>("Children", p => p.Children, p => p.Children),
            ]);

        var closed = entry.Accept(new EntryVisitor());

        closed.Should().Equal("Parent", "Id:Int32", "Price:Nullable`1", "Color:Color", "ref:Child", "collection:Child");
    }

    [Fact]
    public void Duplicate_member_names_are_refused()
    {
        var properties = () => ParentEntry(
            [
                new PropertyEntry<Parent, int>("Id", p => p.Id, p => p.Id, null),
                new PropertyEntry<Parent, int>("Id", p => p.Id, p => p.Id, null),
            ],
            []);
        var navigations = () => ParentEntry(
            [],
            [
                new ReferenceEntry<Parent, Child>("Owner", p => p.Owner, p => p.Owner),
                new CollectionEntry<Parent, Child>("Owner", p => p.Children, p => p.Children),
            ]);

        properties.Should().Throw<ArgumentException>().WithMessage("*two descriptors named 'Id'*");
        navigations.Should().Throw<ArgumentException>().WithMessage("*two descriptors named 'Owner'*");
    }

    private static EntitySetEntry<Parent> ParentEntry(
        IReadOnlyList<PropertyEntry<Parent>> properties,
        IReadOnlyList<NavigationEntry<Parent>> navigations) =>
        new("Parents", () => new Parent(), () => new Parent(), properties, navigations);

    private sealed class Parent
    {
        public int Id { get; set; }

        public decimal? Price { get; set; }

        public Color Color { get; set; }

        public Child? Owner { get; set; }

        public ICollection<Child> Children { get; } = [];
    }

    private sealed class Child
    {
    }

    private sealed class EntryVisitor : IEntitySetEntryVisitor<List<string>>
    {
        public List<string> Visit<T>(EntitySetEntry<T> entry)
            where T : class
        {
            var result = new List<string> { typeof(T).Name };
            var properties = new PropertyVisitor<T>();
            var navigations = new NavigationVisitor<T>();
            result.AddRange(entry.Properties.Select(p => p.Accept(properties)));
            result.AddRange(entry.Navigations.Select(n => n.Accept(navigations)));
            return result;
        }
    }

    private sealed class PropertyVisitor<T> : IPropertyEntryVisitor<T, string>
    {
        public string Visit<TValue>(PropertyEntry<T, TValue> entry) => $"{entry.Name}:{typeof(TValue).Name}";
    }

    private sealed class NavigationVisitor<TParent> : INavigationEntryVisitor<TParent, string>
    {
        public string VisitReference<TChild>(ReferenceEntry<TParent, TChild> entry)
            where TChild : class => $"ref:{typeof(TChild).Name}";

        public string VisitCollection<TChild>(CollectionEntry<TParent, TChild> entry)
            where TChild : class => $"collection:{typeof(TChild).Name}";
    }
}

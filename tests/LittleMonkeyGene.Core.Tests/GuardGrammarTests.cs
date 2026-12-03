using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public class GuardGrammarTests
{
    public static TheoryData<string, Expression<Func<Order, bool>>> Rejected()
    {
        using var db = SalesDb.CreateSeeded();
        var captured = new Customer();
        var customers = db.NewContext().Customers;                      // captured query of entities
        IQueryable<int> ids = db.NewContext().Customers.Select(c => c.Id); // captured IQueryable of scalars
        var customerList = new List<Customer> { captured };
        Expression<Func<Order, bool>> inner = o => o.Id == 1;
        var o = Expression.Parameter(typeof(Order), "o");
        return new()
        {
            { "EF.Property to an entity", o => EF.Property<Customer>(o, "Customer").Name == "Bob" },
            { "cast to an interface", o => ((INamed)o.Customer!).Name == "Bob" },
            { "cast through object", o => ((Customer)(object)o.Customer!).Name == "Bob" },
            { "collection Count property", o => o.Lines.Count == 1 },
            { "selector that navigates a reference", o => o.Lines.Max(l => l.Order.Customer!.Name) == "Bob" },
            { "entity coalesce", o => (o.Customer ?? captured).Name == "Bob" },
            { "entity passed as argument", o => o.Customer!.Equals(captured) },
            { "entity compared with entity", o => o.Customer == captured },
            { "type test on entity", o => o.Customer is INamed },
            { "entity passed to EF.Property", o => EF.Property<string>(o.Customer!, "Name") == "Bob" },
            { "captured entity set", o => customers.Any(c => c.Id == o.CustomerId) },
            { "captured scalar query", o => ids.Contains(o.Id) },
            { "captured entity list through Enumerable", o => customerList.Any(c => c.Id == o.CustomerId) },
            { "captured scalar query through Enumerable", o => Enumerable.Contains(ids, o.Id) },
            { "navigation without binding", o => o.Customer!.Note!.Text == "x" },
            { "invoke", Expression.Lambda<Func<Order, bool>>(Expression.Invoke(inner, o), o) },
            { "block", Expression.Lambda<Func<Order, bool>>(Expression.Block(Expression.Constant(true)), o) },
        };
    }

    public static TheoryData<string, Expression<Func<Order, bool>>> Accepted()
    {
        int? id = 3;
        var name = "Bob";
        var wanted = new[] { 1, 2 };
        return new()
        {
            { "nullable foreign key against captured", o => o.CustomerId == id },
            { "enum", o => o.Status == OrderStatus.Open },
            { "captured string", o => o.Customer!.Name == name },
            { "string method on reference", o => o.Customer!.Name.StartsWith("B") },
            { "null check", o => o.Customer == null },
            { "two references", o => o.Customer!.Address!.City == "Berlin" },
            { "Any with nested lambda", o => o.Lines.Any(l => l.ProductName == "Saw") },
            { "Count method", o => o.Lines.Count() == 1 },
            { "scalar selector", o => o.Lines.Sum(l => l.Quantity) > 2 },
            { "captured scalar array", o => wanted.Contains(o.Id) },
            { "EF.Functions.Like", o => EF.Functions.Like(o.Customer!.Name, "B%") },
            { "negation and or", o => !(o.Customer!.Age > 35) || o.Status == OrderStatus.Closed },
        };
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Rejected_shapes_throw(string shape, Expression<Func<Order, bool>> lambda)
        => Analysing(lambda).Should().Throw<NotSupportedException>(shape);

    [Theory]
    [MemberData(nameof(Accepted))]
    public void Accepted_shapes_pass(string shape, Expression<Func<Order, bool>> lambda)
        => Analysing(lambda).Should().NotThrow(shape);

    [Fact]
    public void Occurrences_follow_their_paths()
        => Analyse(o => o.Customer!.Address!.City == "x" && o.Lines.Any(l => l.Quantity > 1))
            .Should().BeEquivalentTo(new[]
            {
                new Occurrence(typeof(Customer), [new(typeof(Order), "Customer")]),
                new Occurrence(typeof(Address), [new(typeof(Order), "Customer"), new(typeof(Customer), "Address")]),
                new Occurrence(typeof(OrderLine), [new(typeof(Order), "Lines")]),
            });

    private static IReadOnlyList<Occurrence> Analyse(Expression<Func<Order, bool>> lambda)
    {
        // Only the model is needed; the context never opens its connection.
        using var context = new SalesContext(
            new DbContextOptionsBuilder<SalesContext>().UseSqlite("DataSource=:memory:").Options);
        return GuardRewriter.Analyse(lambda, [], SalesModel.Build(), EntityModelIndex.For(context.Model));
    }

    private static Action Analysing(Expression<Func<Order, bool>> lambda) => () => Analyse(lambda);
}

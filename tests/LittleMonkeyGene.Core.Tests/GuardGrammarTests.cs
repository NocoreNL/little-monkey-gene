using System.Linq.Expressions;
using System.Reflection;
using LittleMonkeyGene.Core.Tests.Sales;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// An interface that makes its implementers sequences of orders.
/// </summary>
public interface IOrders : IEnumerable<Order>;

public class GuardGrammarTests
{
    private static MethodInfo AnyLine { get; } = ((MethodCallExpression)((Expression<Func<Order, bool>>)(o => o.Lines.Any(l => true))).Body).Method;

    private static MethodInfo SameCustomer { get; } = ((Func<Customer?, Customer?, bool>)Same).Method;

    private static MethodInfo SpanContains { get; } = ((MethodCallExpression)((Expression<Func<int[], bool>>)(a => a.Contains(1))).Body).Method;

    public static TheoryData<string, LambdaExpression, string> Rejected()
    {
        // The captured queries are never executed: analysis only looks at the tree.
        using var context = ModelOnlyContext();
        var captured = new Customer();
        var customers = context.Customers; // captured query of entities
        IQueryable<int> ids = context.Customers.Select(c => c.Id); // captured IQueryable of scalars
        var customerList = new List<Customer> { captured };
        var customerArray = new[] { captured };
        var bag = new OrderBag();
        IOrders orders = bag;
        Func<int, bool> isBig = q => q > 3;
        Expression<Func<Order, bool>> inner = o => o.Id == 1;
        var o = Expression.Parameter(typeof(Order), "o");
        var l = Expression.Parameter(typeof(OrderLine), "l");
        var stray = Expression.Parameter(typeof(Order), "stray");
        var lines = Expression.Property(o, nameof(Order.Lines));
        var customer = Expression.Property(o, nameof(Order.Customer));
        var bigLine = Expression.Lambda<Func<OrderLine, bool>>(
            Expression.GreaterThan(Expression.Property(l, nameof(OrderLine.Quantity)), Expression.Constant(1)), l);
        Expression NameIs(Expression entity) => Expression.Equal(Expression.Property(entity, nameof(Customer.Name)), Expression.Constant("Bob"));
        Expression<Func<Order, bool>> Predicate(Expression body) => Expression.Lambda<Func<Order, bool>>(body, o);
        const string EntityValue = "*must be a lambda parameter or a registered navigation*";
        return new()
        {
            { "EF.Property to an entity", (Expression<Func<Order, bool>>)(o => EF.Property<Customer>(o, "Customer").Name == "Bob"), EntityValue },
            { "cast to an interface", (Expression<Func<Order, bool>>)(o => ((INamed)o.Customer!).Name == "Bob"), "*members of INamed are not accepted*" },
            { "cast through object", (Expression<Func<Order, bool>>)(o => ((Customer)(object)o.Customer!).Name == "Bob"), EntityValue },
            { "collection Count property", (Expression<Func<Order, bool>>)(o => o.Lines.Count == 1), "*members of a collection of entities*" },
            { "selector that navigates a reference", (Expression<Func<Order, bool>>)(o => o.Lines.Max(l => l.Order.Customer!.Name) == "Bob"), "*selector inside a lambda cannot follow a reference*" },
            { "entity coalesce", (Expression<Func<Order, bool>>)(o => (o.Customer ?? captured).Name == "Bob"), EntityValue },
            { "entity passed as argument", (Expression<Func<Order, bool>>)(o => o.Customer!.Equals(captured)), "*method Object.Equals is not accepted*" },
            { "entity compared with entity", (Expression<Func<Order, bool>>)(o => o.Customer == captured), "*entity can only be compared with null*" },
            { "type test on entity", (Expression<Func<Order, bool>>)(o => o.Customer is INamed), "*TypeIs nodes are not accepted*" },
            { "entity passed to EF.Property", (Expression<Func<Order, bool>>)(o => EF.Property<string>(o.Customer!, "Name") == "Bob"), "*method EF.Property is not accepted*" },
            { "captured entity set", (Expression<Func<Order, bool>>)(o => customers.Any(c => c.Id == o.CustomerId)), "*method Queryable.Any is not accepted*" },
            { "captured scalar query", (Expression<Func<Order, bool>>)(o => ids.Contains(o.Id)), "*method Queryable.Contains is not accepted*" },
            { "captured entity list through Enumerable", (Expression<Func<Order, bool>>)(o => customerList.Any(c => c.Id == o.CustomerId)), EntityValue },
            { "captured scalar query through Enumerable", (Expression<Func<Order, bool>>)(o => Enumerable.Contains(ids, o.Id)), EntityValue },
            { "navigation without binding", (Expression<Func<Order, bool>>)(o => o.Customer!.Note!.Text == "x"), "*Customer.Note is not registered*" },
            { "invoke", Predicate(Expression.Invoke(inner, o)), "*Invoke nodes are not accepted*" },
            { "block", Predicate(Expression.Block(Expression.Constant(true))), "*Block nodes are not accepted*" },
            { "entity conditional", (Expression<Func<Order, bool>>)(o => (o.Status == OrderStatus.Open ? o.Customer : null)!.Name == "Bob"), EntityValue },
            { "entity default", Predicate(NameIs(Expression.Default(typeof(Customer)))), EntityValue },
            { "entity constant", Predicate(NameIs(Expression.Constant(captured))), EntityValue },
            { "covariant nested parameter", (Expression<Func<Order, bool>>)(o => Enumerable.Any<ITenantOwned>(o.Lines, l => l.TenantId == 1)), "*parameter l must be of the element type OrderLine*" },
            { "unbound parameter", Predicate(NameIs(Expression.Property(stray, nameof(Order.Customer)))), "*parameter is not bound by an enclosing lambda*" },
            { "re-bound parameter", Predicate(Expression.OrElse(Expression.Call(AnyLine, lines, bigLine), Expression.Call(AnyLine, lines, bigLine))), "*parameter l is already bound by another lambda*" },
            { "extra entity root parameter", (Expression<Func<Order, Customer, bool>>)((o, c) => c.Name == "Bob"), "*parameter c does not iterate a registered collection navigation*" },
            { "Where over an entity collection", (Expression<Func<Order, bool>>)(o => o.Lines.Where(l => l.Quantity > 1).Any()), EntityValue },
            { "user-defined operator on an entity", Predicate(Expression.Equal(customer, Expression.Constant(null, typeof(Customer)), false, SameCustomer)), "*operator GuardGrammarTests.Same is not accepted*" },
            { "span Contains over entities", (Expression<Func<Order, bool>>)(o => customerArray.Contains(o.Customer!)), "*method MemoryExtensions.Contains is not accepted*" },
            { "span Contains without a captured array", Predicate(Expression.Call(SpanContains, Expression.Default(typeof(ReadOnlySpan<int>)), Expression.Property(o, nameof(Order.Id)))), "*source of MemoryExtensions.Contains must be a captured array*" },
            { "captured entity sequence class", (Expression<Func<Order, bool>>)(o => Enumerable.Count(bag) > 0), EntityValue },
            { "captured entity sequence interface", (Expression<Func<Order, bool>>)(o => orders.Any()), EntityValue },
            { "captured delegate", (Expression<Func<Order, bool>>)(o => o.Lines.Select(l => l.Quantity).Any(isBig)), "*delegate must be written as a lambda*" },
            { "collection compared with null", (Expression<Func<Order, bool>>)(o => o.Lines == null), "*entity can only be compared with null*" },
        };
    }

    public static TheoryData<string, LambdaExpression> Accepted()
    {
        int? id = 3;
        var name = "Bob";
        var wanted = new[] { 1, 2 };
        return new()
        {
            { "nullable foreign key against captured", (Expression<Func<Order, bool>>)(o => o.CustomerId == id) },
            { "enum", (Expression<Func<Order, bool>>)(o => o.Status == OrderStatus.Open) },
            { "captured string", (Expression<Func<Order, bool>>)(o => o.Customer!.Name == name) },
            { "string method on reference", (Expression<Func<Order, bool>>)(o => o.Customer!.Name.StartsWith('B')) },
            { "null check", (Expression<Func<Order, bool>>)(o => o.Customer == null) },
            { "two references", (Expression<Func<Order, bool>>)(o => o.Customer!.Address!.City == "Berlin") },
            { "Any with nested lambda", (Expression<Func<Order, bool>>)(o => o.Lines.Any(l => l.ProductName == "Saw")) },
            { "Count method", (Expression<Func<Order, bool>>)(o => o.Lines.Count() == 1) },
            { "scalar selector", (Expression<Func<Order, bool>>)(o => o.Lines.Sum(l => l.Quantity) > 2) },
            { "captured scalar array", (Expression<Func<Order, bool>>)(o => wanted.Contains(o.Id)) },
            { "EF.Functions.Like", (Expression<Func<Order, bool>>)(o => EF.Functions.Like(o.Customer!.Name, "B%")) },
            { "negation and or", (Expression<Func<Order, bool>>)(o => !(o.Customer!.Age > 35) || o.Status == OrderStatus.Closed) },
            { "navigation registered on a base type", (Expression<Func<PriorityOrder, bool>>)(p => p.Customer!.Name == "Bob" && p.Lines.Any(l => l.Quantity > 1)) },
        };
    }

    [Theory]
    [MemberData(nameof(Rejected), DisableDiscoveryEnumeration = true)]
    public void Rejected_shapes_throw(string shape, LambdaExpression lambda, string reason)
        => Analysing(lambda).Should().Throw<NotSupportedException>(shape).WithMessage(reason);

    [Theory]
    [MemberData(nameof(Accepted), DisableDiscoveryEnumeration = true)]
    public void Accepted_shapes_pass(string shape, LambdaExpression lambda)
        => Analysing(lambda).Should().NotThrow(shape);

    [Fact]
    public void Occurrences_follow_their_paths()
        => Analyse(o => o.Customer!.Address!.City == "x" && o.Lines.Any(l => l.Quantity > 1))
            .Should().Equal(
                new Occurrence(typeof(Customer), [new(typeof(Order), "Customer")]),
                new Occurrence(typeof(Address), [new(typeof(Order), "Customer"), new(typeof(Customer), "Address")]),
                new Occurrence(typeof(OrderLine), [new(typeof(Order), "Lines")]));

    [Fact]
    public void Navigation_registered_with_another_child_type_throws()
    {
        var model = new ApiModelBuilder()
            .Entity<Order>("Orders", _ => { })
            .Entity<Address>("Addresses", _ => { })
            .Reference<Order, Address>("Customer", o => o.Customer!.Address!)
            .Build();
        var analysing = () => Analyse((Expression<Func<Order, bool>>)(o => o.Customer!.Name == "Bob"), model);
        analysing.Should().Throw<NotSupportedException>().WithMessage("*does not lead to Address as registered*");
    }

    [Fact]
    public void Key_names_come_from_the_model()
    {
        using var context = ModelOnlyContext();
        var index = EntityModelIndex.For(context.Model);
        index.KeyNames(typeof(Order)).Should().Equal("Id");
        index.Invoking(i => i.KeyNames(typeof(string))).Should().Throw<InvalidOperationException>().WithMessage("*not an entity type*");
    }

    [Fact]
    public void Key_names_of_a_keyless_type_throw()
    {
        using var context = new KeylessContext();
        var index = EntityModelIndex.For(context.Model);
        index.Invoking(i => i.KeyNames(typeof(Report))).Should().Throw<InvalidOperationException>().WithMessage("*has no primary key*");
    }

    private static bool Same(Customer? left, Customer? right) => ReferenceEquals(left, right);

    // Model only: no query reaches the database, so the provider does not matter.
    private static SalesContext ModelOnlyContext()
        => new(new DbContextOptionsBuilder<SalesContext>().UseSqlite("DataSource=:memory:").Options);

    private static IReadOnlyList<Occurrence> Analyse(LambdaExpression lambda, ApiModel? model = null)
    {
        using var context = ModelOnlyContext();
        return GuardRewriter.Analyse(lambda, [], model ?? SalesModel.Build(), EntityModelIndex.For(context.Model));
    }

    private static IReadOnlyList<Occurrence> Analyse(Expression<Func<Order, bool>> lambda) => Analyse((LambdaExpression)lambda);

    private static Action Analysing(LambdaExpression lambda) => () => Analyse(lambda);
}

/// <summary>
/// A sequence of orders that is one only through an interface it implements.
/// </summary>
public sealed class OrderBag : IOrders
{
    public IEnumerator<Order> GetEnumerator() => Enumerable.Empty<Order>().GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A CLR type derived from an entity type; the navigations it inherits are registered on <see cref="Order"/>.
/// </summary>
public class PriorityOrder : Order;

/// <summary>
/// An entity without a primary key.
/// </summary>
public class Report
{
    public string Title { get; set; } = string.Empty;
}

/// <summary>
/// A model with a keyless entity type; only its model is ever used. Model only: no query reaches the database, so the provider does not matter.
/// </summary>
public sealed class KeylessContext() : DbContext(new DbContextOptionsBuilder<KeylessContext>().UseSqlite("DataSource=:memory:").Options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Report>().HasNoKey();
}

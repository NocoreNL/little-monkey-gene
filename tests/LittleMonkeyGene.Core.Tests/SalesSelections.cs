using System.Linq.Expressions;
using LittleMonkeyGene.Core.Tests.Sales;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// Builders of selections over the Sales model, shared by the projection tests.
/// </summary>
internal static class SalesSelections
{
    internal static NewExpression Create<T>(Expression<Func<T>> create) => (NewExpression)create.Body;

    internal static LambdaExpression M<T, TValue>(Expression<Func<T, TValue>> member) => member;

    internal static EntitySelection Customers(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new Customer()), members, navigations);

    internal static EntitySelection Orders(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new Order()), members, navigations);

    internal static EntitySelection Lines(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new OrderLine()), members, navigations);

    internal static EntitySelection Addresses(LambdaExpression[] members, params NavigationSelection[] navigations)
        => new(Create(() => new Address()), members, navigations);
}

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene.Core.Tests.Exposure;

/// <summary>
/// A property descriptor that reads the property by name; tests only, where reflection is no concern.
/// </summary>
internal sealed record TestProperty(string Name, Type ValueType, bool CanWrite = true) : IPropertyDescriptor
{
    public Expression Access(Expression instance) => Expression.Property(instance, Name);

    public Expression Literal(object? value) => Expression.Constant(value, ValueType);
}

/// <summary>
/// A navigation descriptor that only describes the navigation's shape.
/// </summary>
internal sealed record TestNavigation(string Name, Type TargetType, bool IsCollection) : INavigationDescriptor
{
    public Expression Access(Expression instance) => throw new NotSupportedException();

    public Expression Any(Expression source, Func<ParameterExpression, Expression>? body) => throw new NotSupportedException();

    public Expression All(Expression source, Func<ParameterExpression, Expression> body) => throw new NotSupportedException();
}

/// <summary>
/// An entity set over test descriptors.
/// </summary>
internal sealed class TestSet(string setName, Type clrType, IReadOnlyList<TestProperty> properties, IReadOnlyList<TestNavigation> navigations)
    : IEntitySetDescriptor<TestProperty, TestNavigation>
{
    public string Name => setName;

    public Type ClrType => clrType;

    public TestProperty? Property(string name) => properties.FirstOrDefault(p => p.Name == name);

    public TestNavigation? Navigation(string name) => navigations.FirstOrDefault(n => n.Name == name);
}

/// <summary>
/// Refuses properties of the given CLR types and sets of the given names.
/// </summary>
internal sealed class TestRules(IReadOnlyCollection<Type> refusedTypes, IReadOnlyCollection<string> refusedSets)
    : ExposureRules<TestProperty, TestNavigation>
{
    internal override string KeyConsequence => "the test cannot address it";

    internal override string MissingTarget => "which the test leaves out";

    internal override string? RefuseSet(IEntitySetDescriptor<TestProperty, TestNavigation> set)
        => refusedSets.Contains(set.Name) ? $"Entity set '{set.Name}' is refused." : null;

    internal override string? RefuseProperty(IProperty property, TestProperty descriptor)
        => refusedTypes.Contains(property.ClrType) ? $"has type {property.ClrType.Name}, which the test refuses" : null;
}

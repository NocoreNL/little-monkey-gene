using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiContextAttributeTests
{
    [Fact]
    public void The_generic_form_takes_one_class_and_is_not_inherited()
    {
        var usage = typeof(ApiContextAttribute<>).GetCustomAttribute<AttributeUsageAttribute>();

        usage.Should().NotBeNull();
        usage.ValidOn.Should().Be(AttributeTargets.Class);
        usage.Inherited.Should().BeFalse();
        usage.AllowMultiple.Should().BeFalse();
    }

    [Fact]
    public void The_generic_form_takes_a_DbContext_only()
    {
        var constraints = typeof(ApiContextAttribute<>).GetGenericArguments()[0].GetGenericParameterConstraints();

        constraints.Should().Equal(typeof(DbContext));
    }

    [Fact]
    public void The_attribute_on_the_context_is_not_obsolete()
    {
        typeof(ApiContextAttribute).GetCustomAttribute<ObsoleteAttribute>().Should().BeNull();
        typeof(ApiContextAttribute<>).GetCustomAttribute<ObsoleteAttribute>().Should().BeNull();
    }
}

using Microsoft.EntityFrameworkCore;

namespace LittleMonkeyGene.Core.Tests;

/// <summary>
/// The marker that limits a class to the database contexts it names.
/// </summary>
public sealed class ForContextTests
{
    [Fact]
    public void IForContext_takes_a_DbContext_only()
    {
        var parameter = typeof(IForContext<>).GetGenericArguments().Should().ContainSingle().Subject;

        parameter.GetGenericParameterConstraints().Should().Equal(typeof(DbContext));
        parameter.GenericParameterAttributes.Should().Be(System.Reflection.GenericParameterAttributes.None);
    }

    [Fact]
    public void IForContext_has_no_members()
    {
        typeof(IForContext<>).IsInterface.Should().BeTrue();
        typeof(IForContext<>).GetMembers(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly)
            .Should().BeEmpty();
        typeof(IForContext<>).GetInterfaces().Should().BeEmpty();
    }
}

namespace LittleMonkeyGene.Core.Tests;

public sealed class ApiModelTests
{
    [Fact]
    public void CanNavigate_finds_a_navigation_registered_on_a_base_type()
        => Model().CanNavigate(typeof(Dog), "Owner", typeof(Owner), isCollection: false).Should().BeTrue();

    [Fact]
    public void CanNavigate_refuses_a_registered_navigation_of_the_other_kind()
        => Model().CanNavigate(typeof(Animal), "Owner", typeof(Owner), isCollection: true).Should().BeFalse();

    [Fact]
    public void CanNavigate_refuses_an_unregistered_navigation()
        => Model().CanNavigate(typeof(Animal), "Vet", typeof(Owner), isCollection: false).Should().BeFalse();

    // Owner is registered on Animal only, so a Dog finds it on its base type.
    private static ApiModel Model()
        => new ApiModelBuilder()
            .Entity<Animal>("Animals", _ => { })
            .Entity<Owner>("Owners", _ => { })
            .Reference<Animal, Owner>("Owner", a => a.Owner!)
            .Build();

    private class Animal
    {
        public int Id { get; set; }

        public Owner? Owner { get; set; }

        public Owner? Vet { get; set; }
    }

    private sealed class Dog : Animal;

    private sealed class Owner
    {
        public int Id { get; set; }
    }
}

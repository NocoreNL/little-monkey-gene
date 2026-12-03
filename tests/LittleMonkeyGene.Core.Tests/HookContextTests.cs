namespace LittleMonkeyGene.Core.Tests;

public class HookContextTests
{
    /// <summary>
    /// Hooks receive their dependencies through their constructor. A service provider on the context would invite
    /// the service locator pattern, so none of the context types may expose one.
    /// </summary>
    [Theory]
    [InlineData(typeof(HookContext))]
    [InlineData(typeof(ReadContext))]
    [InlineData(typeof(AuthorizeContext))]
    [InlineData(typeof(WriteContext<object>))]
    public void Hook_contexts_do_not_expose_a_service_provider(Type contextType)
        => contextType.GetProperties()
            .Where(p => typeof(IServiceProvider).IsAssignableFrom(p.PropertyType))
            .Should().BeEmpty();
}

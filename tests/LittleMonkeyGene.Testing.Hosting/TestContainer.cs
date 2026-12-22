namespace LittleMonkeyGene.Testing.Hosting;

/// <summary>
/// The dependency injection container a test host is built on.
/// </summary>
public enum TestContainer
{
    /// <summary>
    /// The Microsoft container, as <c>WebApplication</c> builds it by default.
    /// </summary>
    Microsoft,

    /// <summary>
    /// Autofac, through <c>AutofacServiceProviderFactory</c> with nothing else registered.
    /// </summary>
    Autofac,
}

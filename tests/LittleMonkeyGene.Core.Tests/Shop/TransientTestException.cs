namespace LittleMonkeyGene.Core.Tests.Shop;

public sealed class TransientTestException : Exception
{
    public TransientTestException()
        : base("A simulated transient failure.")
    {
    }
}

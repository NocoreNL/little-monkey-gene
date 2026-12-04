namespace LittleMonkeyGene.OData.Tests.Models;

public enum Size : byte
{
    Small,
    Large,
}

public class Gadget
{
    public Size Size { get; set; }

    public float Weight { get; set; }
}

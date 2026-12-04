namespace LittleMonkeyGene.OData.Tests.Models;

public enum Size : byte
{
    Small,
    Large,
}

[Flags]
public enum Finish : short
{
    None = 0,
    Matte = 1,
    Gloss = 2,
    Textured = 8,
}

public class Gadget
{
    public Size Size { get; set; }

    public float Weight { get; set; }

    public Finish Finish { get; set; }

    public int Count { get; set; }
}

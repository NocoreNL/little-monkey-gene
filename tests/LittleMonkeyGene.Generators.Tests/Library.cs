using Microsoft.CodeAnalysis;

namespace LittleMonkeyGene.Generators.Tests;

/// <summary>
/// An assembly of another project, built by the harness: the reference a compilation takes, and the image a test
/// loads to run it.
/// </summary>
/// <param name="Reference">The metadata reference to the assembly.</param>
/// <param name="Image">The assembly's bytes.</param>
internal sealed record Library(MetadataReference Reference, byte[] Image);

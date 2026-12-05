using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// A property the exposed-model pass keeps.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <param name="Property">The property in the EF Core model.</param>
/// <param name="Descriptor">Its descriptor.</param>
/// <param name="IsKey">Whether the property is part of the primary key.</param>
/// <param name="IsSetByServer">Whether the database sets the property's value on insert: generated, or computed.</param>
internal sealed record ExposedProperty<TProperty>(IProperty Property, TProperty Descriptor, bool IsKey, bool IsSetByServer)
    where TProperty : class, IPropertyDescriptor;

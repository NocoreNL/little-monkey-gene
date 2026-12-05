using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// A property the exposed-model pass keeps.
/// </summary>
/// <typeparam name="TProperty">The adapter's property descriptor type.</typeparam>
/// <param name="Property">The property in the EF Core model.</param>
/// <param name="Descriptor">Its descriptor.</param>
/// <param name="IsKey">Whether the property is part of the primary key.</param>
/// <param name="IsSetByServer">
/// Whether the database always sets the property's value on insert, so that an insert takes none: a generated key, or a
/// property generated on insert and update, or computed. A non-key property with a database default, and one generated
/// only on update, are not.
/// </param>
internal sealed record ExposedProperty<TProperty>(IProperty Property, TProperty Descriptor, bool IsKey, bool IsSetByServer)
    where TProperty : class, IPropertyDescriptor;

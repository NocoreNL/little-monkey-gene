using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// What OData cannot expose in the exposed-model pass: a property whose CLR type has no EDM type.
/// </summary>
/// <param name="types">Maps CLR property types to EDM types.</param>
internal sealed class ODataExposureRules(EdmTypes types) : ExposureRules<IPropertyDescriptor, INavigationDescriptor>
{
    /// <inheritdoc/>
    internal override string KeyConsequence => "the entity cannot be addressed";

    /// <inheritdoc/>
    internal override string MissingTarget => "which has no entity set";

    /// <inheritdoc/>
    internal override string? RefuseProperty(IProperty property, IPropertyDescriptor descriptor)
        => types.Reference(property.ClrType, property.IsNullable) is null
            ? $"has type {TypeNames.Of(property.ClrType)}, which has no EDM type"
            : null;
}

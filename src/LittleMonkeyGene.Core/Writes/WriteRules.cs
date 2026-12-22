using Microsoft.EntityFrameworkCore.Metadata;

namespace LittleMonkeyGene;

/// <summary>
/// Decides, from the EF Core model alone, what a write may give a property: whether the database always sets its value
/// on insert, and why an update may not change it. The exposed model, the protocols' inputs and the core's update
/// checks all follow these rules, so that they agree.
/// </summary>
internal static class WriteRules
{
    // RelationalAnnotationNames.ComputedColumnSql; the relational package is not referenced for one name.
    private const string ComputedColumnSqlAnnotation = "Relational:ComputedColumnSql";

    /// <summary>
    /// Decides whether the database always sets a property's value on insert, so that an insert takes none: a key it
    /// generates, or a property it generates on insert and update or computes. A property it generates only on insert
    /// that is not a key has a database default, which applies when the insert gives no value; one it generates only
    /// on update takes the insert's value.
    /// </summary>
    /// <param name="property">A property of the EF Core model.</param>
    /// <returns>Whether the database always sets the property's value on insert.</returns>
    internal static bool IsSetByServer(IProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return (property.IsPrimaryKey() && (property.ValueGenerated & ValueGenerated.OnAdd) != 0)
            || (property.ValueGenerated & ValueGenerated.OnAddOrUpdate) == ValueGenerated.OnAddOrUpdate
            || property.FindAnnotation(ComputedColumnSqlAnnotation)?.Value is not null;
    }

    /// <summary>
    /// Tells why an update may not change a property, whatever the value: it is part of a key (the primary key or an
    /// alternate one), it is a concurrency token, or the database generates its value.
    /// </summary>
    /// <param name="property">A property of the EF Core model.</param>
    /// <returns>The reason, or <see langword="null"/> when these rules let an update change the property.</returns>
    internal static string? UpdateRefusal(IProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (property.IsKey())
        {
            return "it is part of the key";
        }

        if (property.IsConcurrencyToken)
        {
            return "it is a concurrency token";
        }

        if (property.ValueGenerated != ValueGenerated.Never)
        {
            return "its value is generated";
        }

        return null;
    }

    /// <summary>
    /// Decides whether a replace sets a property: the one rule for which properties a replace sets; every other
    /// property keeps the value the database holds. A replace sets a property that no update refuses to change and
    /// that the database does not always set, so that a key (an alternate one included), a concurrency token, a
    /// generated value and a computed column (one whose value generation is reset included) keep theirs.
    /// </summary>
    /// <param name="property">A property of the EF Core model.</param>
    /// <returns>Whether a replace sets the property.</returns>
    internal static bool IsReplaced(IProperty property)
        => UpdateRefusal(property) is null && !IsSetByServer(property);
}

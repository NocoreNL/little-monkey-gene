using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;

namespace LittleMonkeyGene;

/// <summary>
/// Resolves operations by their name alone, as <see cref="UnqualifiedODataUriResolver"/> does, and also resolves an
/// operation import by the name of its operation qualified with the schema namespace (<c>Shop.PriceCount(…)</c>), so
/// that both forms of every operation name resolve, as <c>Core.DefaultNamespace</c> announces. Like ODataLib's default
/// resolver, it matches names and query option names case-insensitively when no exact match exists. It does not map a
/// system query option written without its <c>$</c> (OData 4.01): <see cref="QueryOptionRules"/> refuses such a name.
/// </summary>
internal sealed class OperationUriResolver : UnqualifiedODataUriResolver
{
    /// <summary>
    /// Initializes a new instance of the <see cref="OperationUriResolver"/> class.
    /// </summary>
    internal OperationUriResolver()
    {
        EnableCaseInsensitive = true;
        EnableNoDollarQueryOptions = false;
    }

    /// <inheritdoc/>
    public override IEnumerable<IEdmOperationImport> ResolveOperationImports(IEdmModel model, string identifier)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(identifier);
        var imports = base.ResolveOperationImports(model, identifier).ToList();
        var dot = identifier.LastIndexOf('.');
        if (dot <= 0 || imports.Count > 0)
        {
            return imports;
        }

        // Only the namespace of the operation the import exposes qualifies it.
        var ns = identifier[..dot];
        return base.ResolveOperationImports(model, identifier[(dot + 1)..])
            .Where(i => string.Equals(i.Operation.Namespace, ns, EnableCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            .ToList();
    }
}

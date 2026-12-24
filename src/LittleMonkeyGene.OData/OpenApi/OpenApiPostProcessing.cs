using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Vocabularies;
using Microsoft.OData.Edm.Vocabularies.V1;
using Microsoft.OpenApi;
using Microsoft.OpenApi.OData;

namespace LittleMonkeyGene;

/// <summary>
/// Repairs what Microsoft's converter writes, so that the OpenAPI document validates and advertises only what the
/// service serves.
/// </summary>
internal static class OpenApiPostProcessing
{
    private const string Capabilities = "Org.OData.Capabilities.V1.";

    // Each query option the converter writes but $search, which RemoveSearch removes everywhere, with the Capabilities term and record property that state whether a set
    // supports it; a null property means the term is a tag.
    private static readonly (string Option, string Term, string? Property)[] QueryOptions =
    [
        ("$filter", "FilterRestrictions", "Filterable"),
        ("$orderby", "SortRestrictions", "Sortable"),
        ("$top", "TopSupported", null),
        ("$skip", "SkipSupported", null),
        ("$count", "CountRestrictions", "Countable"),
        ("$select", "SelectSupport", "Supported"),
        ("$expand", "ExpandRestrictions", "Expandable"),
    ];

    /// <summary>
    /// Replaces the schemas the converter shares between documents (<c>@odata.nextLink</c> and
    /// <c>@odata.deltaLink</c>, static instances of <see cref="ODataConstants"/>) with copies of
    /// this document's own, so that a hook that changes them changes this document only.
    /// </summary>
    /// <param name="document">The document.</param>
    internal static void DetachSharedSchemas(OpenApiDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        new OpenApiWalker(new SharedSchemaCopier()).Walk(document);
    }

    /// <summary>
    /// Rewrites, for OpenAPI 3.0, each nullable reference the converter writes as <c>anyOf</c> of the reference and a
    /// null schema, which 3.0 writes without a type, as <c>allOf</c> of the reference with <c>nullable: true</c>.
    /// </summary>
    /// <param name="document">The document.</param>
    internal static void RepairNullableReferences(OpenApiDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        new OpenApiWalker(new NullableReferenceRepair()).Walk(document);
    }

    /// <summary>
    /// Marks every property that the model marks <c>Core.Computed</c>, or <c>Core.Permissions</c> <c>Read</c> only,
    /// <c>readOnly</c>, where the converter did not; and every navigation property, since the service refuses nested
    /// entities in a body (no deep insert or deep update), while a response holds them when they are expanded.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="model">The EDM model the document was converted from.</param>
    internal static void MarkReadOnly(OpenApiDocument document, IEdmModel model)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(model);
        if (document.Components?.Schemas is not { } schemas)
        {
            return;
        }

        foreach (var type in model.SchemaElements.OfType<IEdmStructuredType>())
        {
            if (type is not IEdmSchemaType named
                || !schemas.TryGetValue(named.FullName(), out var typeSchema)
                || typeSchema.Properties is not { } properties)
            {
                continue;
            }

            var readOnly = type.DeclaredStructuralProperties().Where(p => IsReadOnly(model, p)).Cast<IEdmProperty>()
                .Concat(type.DeclaredNavigationProperties());
            foreach (var property in readOnly)
            {
                if (!properties.TryGetValue(property.Name, out var propertySchema))
                {
                    continue;
                }

                // A reference cannot carry readOnly beside it in 3.0, so it is wrapped.
                if (propertySchema is OpenApiSchema inline)
                {
                    inline.ReadOnly = true;
                }
                else
                {
                    properties[property.Name] = new OpenApiSchema { AllOf = [propertySchema], ReadOnly = true };
                }
            }
        }
    }

    /// <summary>
    /// Removes every path, method and query option the service refuses: paths that start at a nested-only set, <c>$ref</c>
    /// paths, and each method and option the Capabilities annotations of the set a path addresses say is unsupported;
    /// then the paths left without an operation and the shared parameters no operation uses.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="schema">The schema the document was converted from.</param>
    internal static void RemoveUnsupported(OpenApiDocument document, ODataSchema schema)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(schema);
        if (document.Paths is not { } paths)
        {
            return;
        }

        foreach (var (path, item) in paths.ToList())
        {
            RemoveSearch(item);
            var target = PathTarget.Of(schema.Model, path);
            if (target.Root is IEdmEntitySet root && schema.IsNestedOnly(root))
            {
                paths.Remove(path);
                continue;
            }

            if (target.IsReference)
            {
                paths.Remove(path);
                continue;
            }

            if (target.Source is not { } source || item.Operations is not { } operations)
            {
                continue;
            }

            if (target.IsCount && !Supported(schema.Model, source, "CountRestrictions", "Countable"))
            {
                paths.Remove(path);
                continue;
            }

            foreach (var (method, operation) in operations.ToList())
            {
                if (method == HttpMethod.Get)
                {
                    RemoveUnsupportedOptions(schema.Model, source, operation);
                }
                else if (!CanWrite(schema.Model, target, method))
                {
                    operations.Remove(method);
                }
            }

            if (operations.Count == 0)
            {
                paths.Remove(path);
            }
        }

        RemoveUnusedParameters(document);
    }

    // The service supports $search nowhere, so it is removed from every operation. The converter honours each set's
    // SearchRestrictions on the set's own paths and its $count, but still offers $search where no set's capabilities
    // are read: on a collection reached through a navigation, whose navigation property carries no annotation, and on
    // every bound function that returns a collection.
    private static void RemoveSearch(IOpenApiPathItem item)
    {
        foreach (var parameters in (item.Operations ?? []).Values.Select(o => o.Parameters).Append(item.Parameters))
        {
            for (var i = (parameters?.Count ?? 0) - 1; i >= 0; i--)
            {
                if (parameters![i] is { In: ParameterLocation.Query, Name: "$search" })
                {
                    parameters.RemoveAt(i);
                }
            }
        }
    }

    private static void RemoveUnsupportedOptions(IEdmModel model, IEdmNavigationSource source, OpenApiOperation operation)
    {
        if (operation.Parameters is not { } parameters)
        {
            return;
        }

        foreach (var (option, term, property) in QueryOptions)
        {
            if (!Supported(model, source, term, property))
            {
                for (var i = parameters.Count - 1; i >= 0; i--)
                {
                    if (parameters[i] is { In: ParameterLocation.Query } parameter
                        && string.Equals(parameter.Name, option, StringComparison.Ordinal))
                    {
                        parameters.RemoveAt(i);
                    }
                }
            }
        }
    }

    // A write through a navigation is decided by the navigation's restrictions on the set it starts from, and otherwise
    // by the set it addresses. POST adds to a collection; PATCH, PUT and DELETE change one entity.
    private static bool CanWrite(IEdmModel model, PathTarget target, HttpMethod method)
    {
        string term, property;
        if (method == HttpMethod.Post)
        {
            (term, property) = ("InsertRestrictions", "Insertable");
        }
        else if (method == HttpMethod.Patch || method == HttpMethod.Put)
        {
            (term, property) = ("UpdateRestrictions", "Updatable");
        }
        else if (method == HttpMethod.Delete)
        {
            (term, property) = ("DeleteRestrictions", "Deletable");
        }
        else
        {
            return true;
        }

        if (target.Navigation is { } navigation
            && target.Parent is { } parent
            && RestrictedNavigation(model, parent, navigation) is { } restricted
            && restricted.FindProperty(term)?.Value is IEdmRecordExpression restriction)
        {
            return restriction.FindProperty(property)?.Value is not IEdmBooleanConstantExpression { Value: false };
        }

        return Supported(model, target.Source!, term, property);
    }

    private static IEdmRecordExpression? RestrictedNavigation(IEdmModel model, IEdmNavigationSource parent, IEdmNavigationProperty navigation)
        => Annotation(model, parent, "NavigationRestrictions") is IEdmRecordExpression record
            && record.FindProperty("RestrictedProperties")?.Value is IEdmCollectionExpression restricted
                ? restricted.Elements.OfType<IEdmRecordExpression>().FirstOrDefault(r =>
                    r.FindProperty("NavigationProperty")?.Value is IEdmPathExpression path
                    && string.Equals(path.Path, navigation.Name, StringComparison.Ordinal))
                : null;

    // A capability is supported unless the set's annotation says false, as OData's defaults are.
    private static bool Supported(IEdmModel model, IEdmNavigationSource target, string term, string? property)
    {
        var value = Annotation(model, target, term);
        if (property is not null)
        {
            value = (value as IEdmRecordExpression)?.FindProperty(property)?.Value;
        }

        return value is not IEdmBooleanConstantExpression { Value: false };
    }

    // Entity sets and singletons carry annotations; a contained navigation source carries none.
    private static IEdmExpression? Annotation(IEdmModel model, IEdmNavigationSource target, string term)
        => target is IEdmVocabularyAnnotatable annotatable
            ? model.FindVocabularyAnnotations<IEdmVocabularyAnnotation>(annotatable, Capabilities + term).FirstOrDefault()?.Value
            : null;

    private static bool IsReadOnly(IEdmModel model, IEdmProperty property)
    {
        if (model.FindVocabularyAnnotations<IEdmVocabularyAnnotation>(property, CoreVocabularyModel.ComputedTerm).FirstOrDefault()?.Value
            is IEdmBooleanConstantExpression { Value: true })
        {
            return true;
        }

        return model.FindVocabularyAnnotations<IEdmVocabularyAnnotation>(property, CoreVocabularyModel.PermissionsTerm).FirstOrDefault()?.Value
            is IEdmEnumMemberExpression { EnumMembers: { } members }
            && members.Any(m => string.Equals(m.Name, "Read", StringComparison.Ordinal))
            && !members.Any(m => m.Name.Contains("Write", StringComparison.Ordinal));
    }

    // Shared parameters (the query options) that no operation uses any more, such as $search, are dropped too.
    private static void RemoveUnusedParameters(OpenApiDocument document)
    {
        if (document.Components?.Parameters is not { Count: > 0 } shared)
        {
            return;
        }

        var used = (document.Paths ?? [])
            .SelectMany(p => (p.Value.Parameters ?? []).Concat((p.Value.Operations ?? []).Values.SelectMany(o => o.Parameters ?? [])))
            .OfType<OpenApiParameterReference>()
            .Select(r => r.Reference.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var name in shared.Keys.Where(k => !used.Contains(k)).ToList())
        {
            shared.Remove(name);
        }
    }

    /// <summary>
    /// What a path of the document addresses, found by walking its segments through the model: the navigation source
    /// it starts at, the one it ends at and the navigation that led there. A path that calls an operation, or that the
    /// walk cannot follow, has no <see cref="Source"/>, and its operations are left alone.
    /// </summary>
    private readonly record struct PathTarget(
        IEdmNavigationSource? Root,
        IEdmNavigationSource? Source,
        IEdmNavigationSource? Parent,
        IEdmNavigationProperty? Navigation,
        bool IsCount,
        bool IsReference)
    {
        internal static PathTarget Of(IEdmModel model, string path)
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || FindRoot(model.EntityContainer, Name(segments[0])) is not { } root)
            {
                return default;
            }

            IEdmNavigationSource? source = root, parent = null;
            IEdmNavigationProperty? navigation = null;
            bool count = false, reference = false;
            foreach (var segment in segments.Skip(1))
            {
                if (string.Equals(segment, "$count", StringComparison.Ordinal))
                {
                    count = true;
                }
                else if (string.Equals(segment, "$ref", StringComparison.Ordinal))
                {
                    reference = true;
                }
                else if (source?.EntityType.FindProperty(Name(segment)) is IEdmNavigationProperty next)
                {
                    parent = source;
                    navigation = next;
                    source = source.FindNavigationTarget(next);
                }
                else
                {
                    // An operation, a type cast or a property: no set's capabilities describe it.
                    source = null;
                }
            }

            return new PathTarget(root, source, parent, navigation, count, reference);
        }

        private static IEdmNavigationSource? FindRoot(IEdmEntityContainer container, string name)
            => (IEdmNavigationSource?)container.FindEntitySet(name) ?? container.FindSingleton(name);

        // A segment's name without its key or arguments: Products({Id}) is Products.
        private static string Name(string segment)
        {
            var open = segment.IndexOf('(', StringComparison.Ordinal);
            return open < 0 ? segment : segment[..open];
        }
    }

    /// <summary>
    /// Finds each schema that is <c>anyOf</c> a reference and a schema of type null alone, and makes it <c>allOf</c>
    /// the reference, of type null, which 3.0 writes as <c>nullable: true</c>.
    /// </summary>
    private sealed class NullableReferenceRepair : OpenApiVisitorBase
    {
        // Under OAS 3.0.3, nullable without a sibling type may be ignored by strict tools, which then read the
        // reference as not nullable. The shape is chosen because it validates with Microsoft.OpenApi's reader and rule
        // set, unlike the converter's untyped {enum: [null], nullable: true} member, which says nothing in 3.0.
        public override void Visit(IOpenApiSchema schema)
        {
            if (schema is OpenApiSchema { Type: null, AllOf: null or { Count: 0 }, OneOf: null or { Count: 0 } } wrapper
                && wrapper.AnyOf is [OpenApiSchemaReference reference, OpenApiSchema { Type: JsonSchemaType.Null } nullSchema]
                && IsBareNull(nullSchema))
            {
                wrapper.AnyOf = null;
                wrapper.AllOf = [reference];
                wrapper.Type = JsonSchemaType.Null;
            }
        }

        private static bool IsBareNull(OpenApiSchema schema)
            => schema is { AllOf: null or { Count: 0 }, AnyOf: null or { Count: 0 }, OneOf: null or { Count: 0 }, Properties: null or { Count: 0 }, Enum: null or { Count: 0 } };
    }

    /// <summary>
    /// Replaces each property schema that is one of the converter's static, shared instances with a copy.
    /// </summary>
    private sealed class SharedSchemaCopier : OpenApiVisitorBase
    {
        public override void Visit(IOpenApiSchema schema)
        {
            if (schema is not OpenApiSchema { Properties: { Count: > 0 } properties })
            {
                return;
            }

            foreach (var (name, property) in properties.ToList())
            {
                if (ReferenceEquals(property, ODataConstants.OdataNextLink.Value) || ReferenceEquals(property, ODataConstants.OdataDeltaLink.Value))
                {
                    properties[name] = property.CreateShallowCopy();
                }
            }
        }
    }
}

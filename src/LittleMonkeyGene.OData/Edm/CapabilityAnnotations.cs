using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using Microsoft.OData.Edm.Vocabularies;
using Microsoft.OData.Edm.Vocabularies.V1;

namespace LittleMonkeyGene;

/// <summary>
/// States in <c>$metadata</c>, with the terms of the Capabilities vocabulary, what each entity set supports, so that a
/// client, and the OpenAPI document made from the model, see what the service serves and nothing it refuses.
/// </summary>
/// <remarks>
/// <para>
/// Every set: no <c>$search</c>; <c>$filter</c>, <c>$orderby</c>, <c>$top</c>, <c>$skip</c>, <c>$count</c> and
/// <c>$select</c>; <c>$expand</c> where the expansion can build the set's entities and at least one of its navigations,
/// except of the navigations it cannot project; inserts where the set has a factory; updates and deletes. No write goes
/// through a navigation.
/// </para>
/// <para>
/// A nested-only set is reached through navigations alone, and writes through a navigation are refused, so it states
/// that it cannot be read at the top (<c>ReadRestrictions/Readable</c> false) and takes no insert, update or delete; its
/// reads through navigations take the same options as any set's.
/// </para>
/// <para>
/// <c>ExpandRestrictions/MaxLevels</c> is left out: the model is built once per context and shared by every endpoint
/// that serves it, each with its own <see cref="ODataOptions.MaxExpandDepth"/>.
/// </para>
/// </remarks>
internal static class CapabilityAnnotations
{
    private const string Namespace = "Org.OData.Capabilities.V1.";

    private static readonly IEdmTerm Search = Term("SearchRestrictions");
    private static readonly IEdmTerm Filter = Term("FilterRestrictions");
    private static readonly IEdmTerm Sort = Term("SortRestrictions");
    private static readonly IEdmTerm Top = Term("TopSupported");
    private static readonly IEdmTerm Skip = Term("SkipSupported");
    private static readonly IEdmTerm Count = Term("CountRestrictions");
    private static readonly IEdmTerm Expand = Term("ExpandRestrictions");
    private static readonly IEdmTerm Select = Term("SelectSupport");
    private static readonly IEdmTerm Insert = Term("InsertRestrictions");
    private static readonly IEdmTerm Update = Term("UpdateRestrictions");
    private static readonly IEdmTerm Delete = Term("DeleteRestrictions");
    private static readonly IEdmTerm Navigation = Term("NavigationRestrictions");
    private static readonly IEdmTerm Read = Term("ReadRestrictions");

    /// <summary>
    /// Annotates an entity set inline with what it supports. Call it once the set's navigations are bound.
    /// </summary>
    /// <param name="edm">The model the set is in.</param>
    /// <param name="set">The EDM entity set.</param>
    /// <param name="entity">What the set exposes; its set is one of Core's entity sets, built with the adapter's protocol.</param>
    /// <param name="configured">
    /// The API model the projections of expansions read, whose navigations that cannot be projected are stated as not
    /// expandable; <see langword="null"/> states none.
    /// </param>
    internal static void Annotate(
        EdmModel edm,
        IEdmEntitySet set,
        ExposedEntity<IPropertyDescriptor, INavigationDescriptor> entity,
        ApiModel? configured)
    {
        ArgumentNullException.ThrowIfNull(edm);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(entity);

        var writable = !entity.NestedOnly;
        Add(edm, set, Search, Record(("Searchable", Bool(false))));
        Add(edm, set, Filter, Record(("Filterable", Bool(true))));
        Add(edm, set, Sort, Record(("Sortable", Bool(true))));
        Add(edm, set, Top, Bool(true));
        Add(edm, set, Skip, Bool(true));
        Add(edm, set, Count, Record(("Countable", Bool(true))));
        Add(edm, set, Expand, ExpandRestrictions(entity, configured));
        Add(edm, set, Select, Record(("Supported", Bool(true))));
        Add(edm, set, Insert, Record(("Insertable", Bool(writable && Descriptor(entity).CanCreate))));
        Add(edm, set, Update, Record(("Updatable", Bool(writable))));
        Add(edm, set, Delete, Record(("Deletable", Bool(writable))));
        if (entity.NestedOnly)
        {
            // A path cannot start at it: /{Set}, /{Set}(key) and /{Set}/$count answer 404.
            Add(edm, set, Read, Record(("Readable", Bool(false))));
        }

        if (entity.Navigations.Count > 0)
        {
            var restricted = entity.Navigations.Select(n => (IEdmExpression)Record(
                ("NavigationProperty", new EdmNavigationPropertyPathExpression(n.Navigation.Name)),
                ("InsertRestrictions", Record(("Insertable", Bool(false)))),
                ("UpdateRestrictions", Record(("Updatable", Bool(false)))),
                ("DeleteRestrictions", Record(("Deletable", Bool(false))))));
            Add(edm, set, Navigation, Record(("RestrictedProperties", new EdmCollectionExpression(restricted))));
        }
    }

    /// <summary>
    /// States whether the set can be expanded, and which of its navigations cannot: those whose projection cannot set
    /// them, and those that lead to a set whose entities an expansion cannot build. Each is refused with <c>400</c>.
    /// A set none of whose navigations can be expanded, which includes a set without navigations, states that it
    /// cannot be expanded at all, since no <c>$expand</c> of it is served.
    /// </summary>
    private static EdmRecordExpression ExpandRestrictions(ExposedEntity<IPropertyDescriptor, INavigationDescriptor> entity, ApiModel? configured)
    {
        if (!CanExpand(entity))
        {
            return Record(("Expandable", Bool(false)));
        }

        var refused = entity.Navigations
            .Where(n => !CanExpand(n.Target)
                || (configured is not null && ProjectionBuilder.NavigationProblem(configured, entity.Set.ClrType, n.Descriptor.Name) is not null))
            .Select(n => (IEdmExpression)new EdmNavigationPropertyPathExpression(n.Navigation.Name))
            .ToList();
        if (refused.Count == entity.Navigations.Count)
        {
            return Record(("Expandable", Bool(false)));
        }

        return refused.Count == 0
            ? Record(("Expandable", Bool(true)))
            : Record(("Expandable", Bool(true)), ("NonExpandableProperties", new EdmCollectionExpression(refused)));
    }

    private static bool CanExpand(ExposedEntity<IPropertyDescriptor, INavigationDescriptor> entity)
        => Descriptor(entity).CanProject(entity.Keys.Select(k => k.Property.Name));

    // The adapter passes only Core's entity sets to the exposed-model pass, so the cast cannot fail.
    private static EntitySet Descriptor(ExposedEntity<IPropertyDescriptor, INavigationDescriptor> entity)
        => (EntitySet)entity.Set;

    private static void Add(EdmModel edm, IEdmEntitySet set, IEdmTerm term, IEdmExpression value)
    {
        var annotation = new EdmVocabularyAnnotation(set, term, value);
        annotation.SetSerializationLocation(edm, EdmVocabularyAnnotationSerializationLocation.Inline);
        edm.SetVocabularyAnnotation(annotation);
    }

    private static EdmRecordExpression Record(params (string Name, IEdmExpression Value)[] properties)
        => new(properties.Select(p => new EdmPropertyConstructor(p.Name, p.Value)));

    private static EdmBooleanConstant Bool(bool value) => new(value);

    // The Capabilities vocabulary declares the terms, but CapabilitiesVocabularyModel has a field for one only.
    private static IEdmTerm Term(string name)
        => CapabilitiesVocabularyModel.Instance.FindDeclaredTerm(Namespace + name)
            ?? throw new InvalidOperationException($"The Capabilities vocabulary has no term {Namespace}{name}.");
}

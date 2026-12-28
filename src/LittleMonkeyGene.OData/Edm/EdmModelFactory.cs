using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.OData.Edm;
using Microsoft.OData.Edm.Csdl;
using Microsoft.OData.Edm.Vocabularies;
using Microsoft.OData.Edm.Vocabularies.V1;

namespace LittleMonkeyGene;

/// <summary>
/// Builds the EDM model from EF Core's <see cref="IModel"/> and Core's entity sets, built with <see cref="ODataProtocol"/>. Core's
/// <see cref="ExposedModelBuilder"/> decides what is exposed, leaving out with a warning whatever has no descriptor or,
/// by <see cref="ODataExposureRules"/>, no EDM type; this class maps what it keeps to EDM types, sets and bindings, and
/// states what each set supports (<see cref="CapabilityAnnotations"/>).
/// </summary>
internal sealed class EdmModelFactory
{
    /// <summary>
    /// The EDM namespace of a context in the global namespace.
    /// </summary>
    internal const string DefaultNamespace = "Default";

    private const string ContainerName = "Container";

    private const string ComputedDefaultValueTerm = "Org.OData.Core.V1.ComputedDefaultValue";

    // The Core vocabulary declares the term, but CoreVocabularyModel has no field for it.
    private static readonly IEdmTerm ComputedDefaultValue = CoreVocabularyModel.Instance.FindDeclaredTerm(ComputedDefaultValueTerm)
        ?? throw new InvalidOperationException($"The Core vocabulary has no term {ComputedDefaultValueTerm}.");

    private readonly EdmModel _edm = new();
    private readonly string _namespace;
    private readonly EdmTypes _types;
    private readonly Dictionary<string, Type> _typeNames = new(StringComparer.Ordinal);
    private readonly Func<Type, string, Type, bool, bool>? _canNavigate;
    private readonly ApiModel? _configured;

    private EdmModelFactory(string schemaNamespace, Func<Type, string, Type, bool, bool>? canNavigate, ApiModel? configured)
    {
        _namespace = schemaNamespace;
        _canNavigate = canNavigate;
        _configured = configured;
        _types = new EdmTypes(_edm, schemaNamespace, ReserveName);
    }

    /// <summary>
    /// Builds the EDM model.
    /// </summary>
    /// <param name="model">The EF Core model.</param>
    /// <param name="sets">Core's entity sets, one per <c>DbSet</c>, built with <see cref="ODataProtocol"/>.</param>
    /// <param name="logger">Receives one warning per thing left out of the model.</param>
    /// <param name="schemaNamespace">The EDM namespace, normally the context's CLR namespace; <c>Default</c> if none.</param>
    /// <param name="canNavigate">
    /// Tells whether the API can follow a navigation, given the parent type, the name, the target type and whether it
    /// is a collection; a navigation it cannot follow is left out with a warning. <see langword="null"/> accepts all.
    /// </param>
    /// <param name="operations">
    /// Core's operations, each exposed as a function or action with its entry in <paramref name="entries"/>; an
    /// operation without one, or with a type the model cannot describe, is left out with a warning.
    /// </param>
    /// <param name="entries">The entries of the operation table, which describe the operations' parameters.</param>
    /// <param name="configured">
    /// The API model whose configuration applies: hidden sets and navigations are left out without a warning, and a
    /// nested-only set stays, for the navigations that lead to it, but out of the service document.
    /// <see langword="null"/> applies no configuration.
    /// </param>
    /// <param name="context">
    /// The simple name of the database context, which every warning logged names, so that the warnings of two contexts
    /// can be told apart; <see langword="null"/> names it "the context".
    /// </param>
    /// <returns>The model and the sets and operations it exposes.</returns>
    /// <exception cref="InvalidOperationException">
    /// A descriptor does not match the EF model, a key property has no descriptor or no EDM type, or a name is taken
    /// twice in the namespace or the entity container.
    /// </exception>
    internal static ODataSchema Build(
        IModel model,
        IReadOnlyList<EntitySet> sets,
        ILogger logger,
        string? schemaNamespace = null,
        Func<Type, string, Type, bool, bool>? canNavigate = null,
        IReadOnlyList<OperationBinding>? operations = null,
        IReadOnlyList<OperationEntry>? entries = null,
        ApiModel? configured = null,
        string? context = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(logger);

        var factory = new EdmModelFactory(string.IsNullOrEmpty(schemaNamespace) ? DefaultNamespace : schemaNamespace, canNavigate, configured);
        var schema = factory.Build(model, sets, operations ?? [], entries ?? []);
        foreach (var warning in schema.Warnings)
        {
            ODataLog.ModelWarning(logger, context ?? "the context", warning);
        }

        return schema;
    }

    /// <summary>
    /// A reference is always optional in the EDM, even over a required foreign key: the target's filters can hide it,
    /// and the service then answers it as missing (<c>null</c>, or <c>204</c> for the navigation itself).
    /// </summary>
    private static EdmMultiplicity Multiplicity(INavigationBase navigation)
        => navigation.IsCollection ? EdmMultiplicity.Many : EdmMultiplicity.ZeroOrOne;

    private ODataSchema Build(
        IModel model,
        IReadOnlyList<EntitySet> sets,
        IReadOnlyList<OperationBinding> operations,
        IReadOnlyList<OperationEntry> entries)
    {
        // The rules get their own EdmTypes, so that the enum types they look up are not added to the EDM model yet:
        // each is added where the first property of its type is mapped below, which keeps the order of $metadata.
        var probe = new EdmTypes(new EdmModel(), _namespace, clrType => clrType.Name);
        var exposed = ExposedModelBuilder.Build(model, sets, new ODataExposureRules(probe), _canNavigate, _configured);

        var container = new EdmEntityContainer(_namespace, ContainerName);
        _edm.AddElement(container);

        // First every entity type and set, so that navigations can be bound to any of them afterwards.
        var edm = new Dictionary<ExposedEntity<IPropertyDescriptor, INavigationDescriptor>, (EdmEntityType Type, EdmEntitySet Set)>();
        foreach (var entity in exposed.Entities)
        {
            var edmType = new EdmEntityType(_namespace, ReserveName(entity.Set.ClrType));
            _edm.AddElement(edmType);
            var structural = new Dictionary<string, EdmStructuralProperty>(StringComparer.Ordinal);
            foreach (var property in entity.Properties)
            {
                // The rules refused every property without an EDM type, so each one has one here.
                var type = _types.Scalar(property.Property.ClrType, property.Property.IsNullable)!;
                var edmProperty = edmType.AddStructuralProperty(property.Property.Name, type);
                structural[property.Property.Name] = edmProperty;
                AnnotateWrites(edmProperty, property);
            }

            edmType.AddKeys(entity.Keys.Select(k => structural[k.Property.Name]));

            // A nested-only set stays as the target of the navigations that lead to it, but is not listed.
            var edmSet = container.AddEntitySet(entity.Set.Name, edmType, includeInServiceDocument: !entity.NestedOnly);
            AnnotateConcurrency(edmSet, entity, structural);
            edm[entity] = (edmType, edmSet);
        }

        foreach (var entity in exposed.Entities)
        {
            var (edmType, edmSet) = edm[entity];
            foreach (var navigation in entity.Navigations)
            {
                var targetSet = edm[navigation.Target].Set;
                var edmNavigation = edmType.AddUnidirectionalNavigation(new EdmNavigationPropertyInfo
                {
                    Name = navigation.Navigation.Name,
                    Target = targetSet.EntityType,
                    TargetMultiplicity = Multiplicity(navigation.Navigation),
                });
                edmSet.AddNavigationTarget(edmNavigation, targetSet);
            }

            CapabilityAnnotations.Annotate(_edm, edmSet, entity, _configured);
        }

        // Last, so that every type an operation's name is checked against is in the model.
        var operationEdm = new OperationEdm(
            _edm,
            container,
            _namespace,
            _types,
            edm.ToDictionary(e => e.Key.Set.ClrType, e => e.Value.Set),
            name => _typeNames.GetValueOrDefault(name));
        var added = operationEdm.Add(operations, entries);
        return new ODataSchema(_edm, exposed, [.. exposed.Warnings, .. operationEdm.Warnings], added, _types.Records());
    }

    /// <summary>
    /// Marks a set whose entity type has concurrency tokens with <c>Core.OptimisticConcurrency</c>, which tells clients
    /// that its entities carry ETags. It names the token properties when every one of them is exposed; otherwise the
    /// collection is empty, which the Core vocabulary reads as an ETag computed in a way the service does not describe.
    /// </summary>
    private void AnnotateConcurrency(
        EdmEntitySet edmSet,
        ExposedEntity<IPropertyDescriptor, INavigationDescriptor> entity,
        Dictionary<string, EdmStructuralProperty> structural)
    {
        var tokens = ConcurrencyTokens.Of(entity.EntityType);
        if (tokens.Count == 0)
        {
            return;
        }

        IReadOnlyList<IEdmStructuralProperty> properties = tokens.All(t => structural.ContainsKey(t.Name))
            ? [.. tokens.Select(t => structural[t.Name])]
            : [];
        _edm.SetOptimisticConcurrencyAnnotation(edmSet, properties, EdmVocabularyAnnotationSerializationLocation.Inline);
    }

    /// <summary>
    /// Marks how the service treats a property's value on a write. <c>Core.Computed</c>: a concurrency token, a key the
    /// database generates, or a property it generates on insert and update or computes; inserts and updates ignore a
    /// value the body gives it (OData 4.01 §11.4.2, §11.4.3). <c>Core.ComputedDefaultValue</c> and
    /// <c>Core.Immutable</c>: a property with a database default, which an insert takes and generates when the body
    /// gives none, and which updates ignore, since the core refuses to change it. <c>Core.Immutable</c>: a property
    /// the database generates on update only, which an insert takes and updates ignore. A property without a setter is
    /// marked read-only with <c>Core.Permissions</c> <c>Read</c> only (and <c>Core.Computed</c> if it is computed), since
    /// the other two say a client may provide a value; inserts and updates ignore its value.
    /// </summary>
    private void AnnotateWrites(EdmStructuralProperty edmProperty, ExposedProperty<IPropertyDescriptor> property)
    {
        var generated = property.Property.ValueGenerated;

        // ComputedDefaultValue and Immutable say a client may provide a value, which it cannot without a setter.
        var writable = property.Descriptor.CanWrite;
        if (ODataSchema.IsComputed(property))
        {
            AnnotateTag(edmProperty, CoreVocabularyModel.ComputedTerm);
        }
        else if (writable && generated == ValueGenerated.OnAdd)
        {
            AnnotateTag(edmProperty, ComputedDefaultValue);
            AnnotateTag(edmProperty, CoreVocabularyModel.ImmutableTerm);
        }
        else if (writable && generated != ValueGenerated.Never)
        {
            AnnotateTag(edmProperty, CoreVocabularyModel.ImmutableTerm);
        }

        if (!writable)
        {
            var permission = (IEdmEnumType)CoreVocabularyModel.PermissionsTerm.Type.Definition;
            var read = permission.Members.Single(m => string.Equals(m.Name, "Read", StringComparison.Ordinal));
            Annotate(new EdmVocabularyAnnotation(edmProperty, CoreVocabularyModel.PermissionsTerm, new EdmEnumMemberExpression(read)));
        }
    }

    private void AnnotateTag(EdmStructuralProperty edmProperty, IEdmTerm term)
        => Annotate(new EdmVocabularyAnnotation(edmProperty, term, new EdmBooleanConstant(true)));

    private void Annotate(EdmVocabularyAnnotation annotation)
    {
        annotation.SetSerializationLocation(_edm, EdmVocabularyAnnotationSerializationLocation.Inline);
        _edm.SetVocabularyAnnotation(annotation);
    }

    private string ReserveName(Type clrType)
    {
        if (clrType.IsGenericType)
        {
            throw new InvalidOperationException(
                $"The type {TypeNames.Of(clrType)} in the OData model is generic; its CLR name {clrType.Name} is not an EDM identifier.");
        }

        if (string.Equals(clrType.Name, ContainerName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The type {clrType.Name} in the OData model has the name of the EDM entity container; schema element names must be unique within the namespace.");
        }

        return _typeNames.TryAdd(clrType.Name, clrType)
            ? clrType.Name
            : throw new InvalidOperationException(
                $"Two types in the OData model are named {clrType.Name}; EDM type names must be unique within the namespace.");
    }
}

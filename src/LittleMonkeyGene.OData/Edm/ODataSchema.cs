using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using Microsoft.OpenApi;

namespace LittleMonkeyGene;

/// <summary>
/// The EDM model of a context and the entity sets and operations it exposes, built once at startup.
/// </summary>
internal sealed class ODataSchema
{
    private readonly ExposedModel<IPropertyDescriptor, INavigationDescriptor> _exposed;
    private readonly Dictionary<string, ODataEntitySet> _byName;
    private readonly Dictionary<Type, ODataEntitySet> _byType;
    private readonly Dictionary<(Type EntityType, string Navigation), string> _projectionProblems = [];
    private readonly Dictionary<IEdmOperation, ODataOperation> _operations;
    private readonly Dictionary<IEdmOperationImport, ODataOperation> _imports;
    private readonly HashSet<string> _operationNames;
    private readonly HashSet<string> _nestedOnly;
    private readonly IReadOnlyDictionary<IEdmComplexType, RecordEntry> _records;
    private readonly Lazy<byte[]> _metadata;
    private readonly ConcurrentDictionary<OpenApiSpecVersion, Lazy<byte[]>> _openApi = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ODataSchema"/> class.
    /// </summary>
    /// <param name="model">The EDM model.</param>
    /// <param name="exposed">What the EDM model exposes of the EF Core model: the sets, properties and navigations.</param>
    /// <param name="warnings">What was left out of the model, and why.</param>
    /// <param name="operations">The operations in the EDM model.</param>
    /// <param name="records">The record of every complex type in the EDM model.</param>
    internal ODataSchema(
        IEdmModel model,
        ExposedModel<IPropertyDescriptor, INavigationDescriptor> exposed,
        IReadOnlyList<string> warnings,
        IReadOnlyList<ODataOperation> operations,
        IReadOnlyDictionary<IEdmComplexType, RecordEntry> records)
    {
        _records = records;
        _exposed = exposed;
        Model = model;
        Warnings = warnings;
        _operations = operations.ToDictionary(o => o.Edm);
        _imports = operations.Where(o => o.Import is not null).ToDictionary(o => o.Import!);

        // Case-insensitive, as the URI resolver matches names when nothing matches exactly.
        _operationNames = new HashSet<string>(operations.Select(o => o.Edm.Name), StringComparer.OrdinalIgnoreCase);
        _metadata = new Lazy<byte[]>(() => ODataDocuments.Csdl(model), LazyThreadSafetyMode.ExecutionAndPublication);

        // The exposed model holds the sets the factory was given, which are all OData's own: the adapter passes only its
        // own sets to the exposed-model pass, so the cast cannot fail.
        var sets = exposed.Entities.Select(e => (ODataEntitySet)e.Set).ToList();
        _byName = sets.ToDictionary(s => s.Name, StringComparer.Ordinal);
        _byType = sets.ToDictionary(s => s.ClrType);
        _nestedOnly = new HashSet<string>(exposed.Entities.Where(e => e.NestedOnly).Select(e => e.Set.Name), StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the EDM model.
    /// </summary>
    internal IEdmModel Model { get; }

    /// <summary>
    /// Gets or sets EF Core's name of the database provider the schema was built from, or <see langword="null"/> when it is
    /// not known.
    /// </summary>
    internal string? ProviderName { get; set; }

    /// <summary>
    /// Gets what was left out of the model, and why; each was also logged as a warning.
    /// </summary>
    internal IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Gets a value indicating whether any entity set is nested-only.
    /// </summary>
    internal bool HasNestedOnlySets => _nestedOnly.Count > 0;

    /// <summary>
    /// Gets the metadata document as UTF-8 CSDL XML, written on first use.
    /// </summary>
    internal byte[] Metadata => _metadata.Value;

    /// <summary>
    /// Decides whether an exposed property is computed by the service, which <c>$metadata</c> marks with
    /// <c>Core.Computed</c> and an insert ignores: a concurrency token, a key the database generates, or a property the
    /// database generates on insert and update, or computes.
    /// </summary>
    /// <param name="property">An exposed property.</param>
    /// <returns>Whether the property is computed.</returns>
    internal static bool IsComputed(ExposedProperty<IPropertyDescriptor> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.IsSetByServer || property.Property.IsConcurrencyToken;
    }

    /// <summary>
    /// Decides whether an update ignores a value a body gives an exposed property, because the core refuses to change
    /// it: a computed property, or one the database generates on insert only (a database default) or on update only.
    /// A key is ignored too, but for another reason: the URL gives it.
    /// </summary>
    /// <param name="property">An exposed property.</param>
    /// <returns>Whether an update ignores the property's value.</returns>
    internal static bool IsIgnoredOnUpdate(ExposedProperty<IPropertyDescriptor> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return IsComputed(property) || property.Property.ValueGenerated != ValueGenerated.Never;
    }

    /// <summary>
    /// Gives the OpenAPI document of a version as UTF-8 JSON, built on first use and then served as built.
    /// </summary>
    /// <param name="version">The OpenAPI version.</param>
    /// <param name="serviceRoot">
    /// The service root, ending in a slash, which becomes the document's server URL; only the call that builds a
    /// version's document uses it, as the document is built once per version.
    /// </param>
    /// <param name="configure">The host's hook, run on the document before it is written, or <see langword="null"/>.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// Concurrent first calls for a version build its document once and share it. When the build throws, the hook
    /// included, the exception reaches every call that waited for that build, and nothing is kept: the next call
    /// builds it again.
    /// </remarks>
    internal byte[] OpenApi(OpenApiSpecVersion version, Uri serviceRoot, Action<OpenApiDocument>? configure)
    {
        ArgumentNullException.ThrowIfNull(serviceRoot);
        if (!_openApi.TryGetValue(version, out var entry))
        {
            entry = _openApi.GetOrAdd(
                version,
                static (v, build) => new Lazy<byte[]>(
                    () => OpenApiDocuments.Build(build.Schema, build.ServiceRoot, v, build.Configure),
                    LazyThreadSafetyMode.ExecutionAndPublication),
                (Schema: this, ServiceRoot: serviceRoot, Configure: configure));
        }

        try
        {
            return entry.Value;
        }
        catch
        {
            // Lazy keeps the exception; the entry is dropped, unless another call already replaced it, so the next
            // call retries.
            _openApi.TryRemove(new KeyValuePair<OpenApiSpecVersion, Lazy<byte[]>>(version, entry));
            throw;
        }
    }

    /// <summary>
    /// Finds the descriptor of an EDM entity set.
    /// </summary>
    /// <param name="set">The EDM entity set.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the set is not in this model.</returns>
    internal ODataEntitySet? FindSet(IEdmEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Container == Model.EntityContainer ? _byName.GetValueOrDefault(set.Name) : null;
    }

    /// <summary>
    /// Tells whether an EDM entity set is nested-only: it is in the model as the target of navigations, but a path
    /// cannot start at it.
    /// </summary>
    /// <param name="set">The EDM entity set.</param>
    /// <returns>Whether the set is nested-only.</returns>
    internal bool IsNestedOnly(IEdmEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return set.Container == Model.EntityContainer && _nestedOnly.Contains(set.Name);
    }

    /// <summary>
    /// Tells whether a name, unqualified, is the name of an operation of this model, ignoring case.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether an operation has that name.</returns>
    internal bool IsOperationName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _operationNames.Contains(name);
    }

    /// <summary>
    /// Finds the operation of an EDM function or action.
    /// </summary>
    /// <param name="operation">The EDM function or action, as the URI parser resolved it.</param>
    /// <returns>The operation, or <see langword="null"/> if it is not in this model.</returns>
    internal ODataOperation? FindOperation(IEdmOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return _operations.GetValueOrDefault(operation);
    }

    /// <summary>
    /// Finds the operation of an EDM function or action import.
    /// </summary>
    /// <param name="import">The import, as the URI parser resolved it.</param>
    /// <returns>The operation, or <see langword="null"/> if the import is not in this model.</returns>
    internal ODataOperation? FindOperation(IEdmOperationImport import)
    {
        ArgumentNullException.ThrowIfNull(import);
        return _imports.GetValueOrDefault(import);
    }

    /// <summary>
    /// Finds the record a complex type describes, whose getters read a complex value.
    /// </summary>
    /// <param name="type">The complex type.</param>
    /// <returns>The record, or <see langword="null"/> if the type is not a record of this model.</returns>
    internal RecordEntry? FindRecord(IEdmComplexType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _records.GetValueOrDefault(type);
    }

    /// <summary>
    /// Finds the EDM entity set of an entity set.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>The EDM entity set.</returns>
    /// <exception cref="InvalidOperationException">The set is not in the EDM model.</exception>
    internal IEdmEntitySet EdmSet(ODataEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return Model.EntityContainer.FindEntitySet(set.Name)
            ?? throw new InvalidOperationException($"The entity set '{set.Name}' is not in the EDM model.");
    }

    /// <summary>
    /// Finds the entity set of an entity type.
    /// </summary>
    /// <param name="clrType">The entity type.</param>
    /// <returns>The descriptor, or <see langword="null"/> if the type has no entity set in this model.</returns>
    internal ODataEntitySet? FindSet(Type clrType)
    {
        ArgumentNullException.ThrowIfNull(clrType);
        return _byType.GetValueOrDefault(clrType);
    }

    /// <summary>
    /// Finds the descriptor of a property of a set that is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="name">The name of the property.</param>
    /// <returns>
    /// The descriptor, or <see langword="null"/> if the property is not in the model or the set is not in this schema.
    /// </returns>
    internal IPropertyDescriptor? Property(ODataEntitySet set, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Entity(set)?.Property(name);
    }

    /// <summary>
    /// Asks Core, once for every exposed navigation, why its projection could not set the navigation
    /// (<see cref="ProjectionBuilder.NavigationProblem(ApiModel, Type, string)"/>), so that an expansion of one is
    /// refused before it runs. It reads the API model's registration, the template the projection uses, not the
    /// adapter's descriptor.
    /// </summary>
    /// <param name="model">The hook table the projection reads.</param>
    internal void CheckProjections(ApiModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        foreach (var entity in _exposed.Entities)
        {
            foreach (var navigation in entity.Navigations)
            {
                if (ProjectionBuilder.NavigationProblem(model, entity.Set.ClrType, navigation.Descriptor.Name) is { } problem)
                {
                    _projectionProblems[(entity.Set.ClrType, navigation.Descriptor.Name)] = problem;
                }
            }
        }
    }

    /// <summary>
    /// Gives why the projection cannot set a navigation of a set, as <see cref="CheckProjections"/> found it.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <returns>The reason, or <see langword="null"/> when the navigation can be expanded or was not checked.</returns>
    internal string? ProjectionProblem(ODataEntitySet set, string name)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(name);
        return _projectionProblems.GetValueOrDefault((set.ClrType, name));
    }

    /// <summary>
    /// Finds the descriptor of a navigation of a set that is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="name">The name of the navigation.</param>
    /// <returns>
    /// The descriptor, or <see langword="null"/> if the navigation is not in the model or the set is not in this
    /// schema.
    /// </returns>
    internal INavigationDescriptor? Navigation(ODataEntitySet set, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Entity(set)?.Navigation(name);
    }

    /// <summary>
    /// Gives the property descriptors of a set that are in the EDM model, in descriptor order. Descriptors of
    /// properties EF ignores, of owned references and of properties without an EDM type are not; serialization,
    /// <c>$select</c> and inserts use only these.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>The exposed property descriptors; empty if the set is not in the model.</returns>
    internal IReadOnlyList<ODataProperty<T>> ExposedProperties<T>(ODataEntitySet<T> set)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(set);
        return Entity(set) is { } entity ? [.. set.Properties.Where(p => entity.Property(p.Name) is not null)] : [];
    }

    /// <summary>
    /// Gives the navigation descriptors of a set that are in the EDM model, in descriptor order.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>The exposed navigation descriptors; empty if the set is not in the model.</returns>
    internal IReadOnlyList<ODataNavigation<T>> ExposedNavigations<T>(ODataEntitySet<T> set)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(set);
        return Entity(set) is { } entity ? [.. set.Navigations.Where(n => entity.Navigation(n.Name) is not null)] : [];
    }

    /// <summary>
    /// Decides whether a property or navigation of a set is in the EDM model.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="member">The name of the property or navigation.</param>
    /// <returns>Whether the member is in the model.</returns>
    internal bool IsExposed(ODataEntitySet set, string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return Entity(set) is { } entity && (entity.Property(member) is not null || entity.Navigation(member) is not null);
    }

    /// <summary>
    /// Decides whether a property of a set is computed by the service, which <c>$metadata</c> marks with
    /// <c>Core.Computed</c>: a concurrency token, a key the database generates, or a property the database generates
    /// on insert and update, or computes. OData 4.01 §11.4.2 has a client omit it from an insert, and the service ignore
    /// a value the body gives it.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="property">The name of the property.</param>
    /// <returns>Whether the property is computed; <see langword="false"/> if the set is not in this schema.</returns>
    internal bool IsComputed(ODataEntitySet set, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Find(set, property) is { } exposed && IsComputed(exposed);
    }

    /// <summary>
    /// Decides whether an update ignores a value a body gives a property of a set (OData 4.01 §11.4.3): a computed
    /// property, or one the database generates on insert only (marked <c>Core.ComputedDefaultValue</c> and
    /// <c>Core.Immutable</c>) or on update only (marked <c>Core.Immutable</c>), which the core refuses to change. Keys,
    /// which the URL gives, are the caller's to leave out.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="property">The name of the property.</param>
    /// <returns>Whether an update ignores the value; <see langword="false"/> if the set is not in this schema.</returns>
    internal bool IsIgnoredOnUpdate(ODataEntitySet set, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Find(set, property) is { } exposed && IsIgnoredOnUpdate(exposed);
    }

    /// <summary>
    /// Decides whether a set's entities carry a concurrency token: the EF Core model marks at least one property of the
    /// entity type, exposed or not, shadow properties included, as a concurrency token.
    /// </summary>
    /// <param name="set">An entity set of this schema.</param>
    /// <returns>Whether the set has a concurrency token; <see langword="false"/> if the set is not in this schema.</returns>
    internal bool HasConcurrency(ODataEntitySet set)
        => Entity(set) is { } entity && ConcurrencyTokens.Of(entity.EntityType).Count > 0;

    /// <summary>
    /// Gives a parsed key as the core takes it: each part converted to the CLR type of its property, in the order of
    /// the EF Core primary key, matched by name, so that a key written in another order addresses the same entity.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="key">The key, parsed against this schema's model.</param>
    /// <returns>The single value of a one-part key; an <see cref="object"/> array in key order otherwise.</returns>
    /// <exception cref="InvalidOperationException">The set is not in this schema, or a key part has no descriptor or no value.</exception>
    /// <exception cref="ODataRequestException">A key value does not fit its property.</exception>
    internal object KeyOf<T>(ODataEntitySet<T> set, KeySegment key)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        var entity = Entity(set)
            ?? throw new InvalidOperationException($"The entity set '{set.Name}' is not in this schema.");
        var properties = entity.EntityType.FindPrimaryKey()!.Properties;
        var parts = new object[properties.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var name = properties[i].Name;
            var descriptor = set.FindProperty(name)
                ?? throw new InvalidOperationException($"The key property '{name}' of '{set.Name}' has no descriptor.");
            var value = key.Keys.FirstOrDefault(k => string.Equals(k.Key, name, StringComparison.Ordinal)).Value;
            parts[i] = descriptor.ClrValue(value)
                ?? throw new InvalidOperationException($"The key of '{set.Name}' has no value for '{name}'.");
        }

        return parts.Length == 1 ? parts[0] : parts;
    }

    /// <summary>
    /// Gives the key of a read entity as the core takes it, in the order of the EF Core primary key.
    /// </summary>
    /// <typeparam name="T">The entity type.</typeparam>
    /// <param name="set">An entity set of this schema.</param>
    /// <param name="entity">An entity read through the set.</param>
    /// <returns>The single value of a one-part key; an <see cref="object"/> array in key order otherwise.</returns>
    /// <exception cref="InvalidOperationException">The set is not in this schema, or a key part has no descriptor or no value.</exception>
    internal object KeyOf<T>(ODataEntitySet<T> set, T entity)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        var exposed = Entity(set)
            ?? throw new InvalidOperationException($"The entity set '{set.Name}' is not in this schema.");
        var parts = exposed.EntityType.FindPrimaryKey()!.Properties
            .Select(p => (set.FindProperty(p.Name)
                    ?? throw new InvalidOperationException($"The key property '{p.Name}' of '{set.Name}' has no descriptor.")).Get(entity)
                ?? throw new InvalidOperationException($"The key of '{set.Name}' has no value for '{p.Name}'."))
            .ToArray();
        return parts.Length == 1 ? parts[0] : parts;
    }

    /// <summary>
    /// Finds an exposed property of a set by name.
    /// </summary>
    /// <param name="set">An entity set.</param>
    /// <param name="property">The name of the property.</param>
    /// <returns>The exposed property, or <see langword="null"/> if it or the set is not in this schema.</returns>
    private ExposedProperty<IPropertyDescriptor>? Find(ODataEntitySet set, string property)
        => Entity(set)?.Properties.FirstOrDefault(p => string.Equals(p.Property.Name, property, StringComparison.Ordinal));

    /// <summary>
    /// Finds the exposed entity of a set, which only the set this schema was built with has; another set of the same
    /// entity type has none.
    /// </summary>
    /// <param name="set">An entity set.</param>
    /// <returns>The exposed entity, or <see langword="null"/> if the set is not in this schema.</returns>
    private ExposedEntity<IPropertyDescriptor, INavigationDescriptor>? Entity(ODataEntitySet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return FindSet(set.ClrType) == set ? _exposed.Find(set.ClrType) : null;
    }
}

using Microsoft.OData.Edm;

namespace LittleMonkeyGene;

/// <summary>
/// Adds Core's operations to the EDM model: a function or action per operation, bound to an entity type or a
/// collection of one, or unbound with an import on the entity container, and the complex types of the records they
/// take and return. Each operation is paired with its entry in the operation table, which describes its parameters;
/// an operation without an entry, or with a type the model cannot describe, is left out with a warning.
/// </summary>
internal sealed class OperationEdm
{
    /// <summary>
    /// The name of the binding parameter of a bound operation.
    /// </summary>
    internal const string BindingParameter = "bindingParameter";

    private readonly EdmModel _edm;
    private readonly EdmEntityContainer _container;
    private readonly string _namespace;
    private readonly EdmTypes _types;
    private readonly IReadOnlyDictionary<Type, EdmEntitySet> _sets;
    private readonly Func<string, Type?> _typeNamed;
    private readonly List<string> _warnings = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="OperationEdm"/> class.
    /// </summary>
    /// <param name="edm">The model the operations are added to.</param>
    /// <param name="container">The entity container imports are added to.</param>
    /// <param name="schemaNamespace">The namespace of the operations.</param>
    /// <param name="types">Maps the CLR types of parameters and results to EDM types.</param>
    /// <param name="sets">The EDM entity set of every exposed entity type.</param>
    /// <param name="typeNamed">Gives the CLR type of the EDM type of a name in the namespace, or <see langword="null"/>.</param>
    internal OperationEdm(
        EdmModel edm,
        EdmEntityContainer container,
        string schemaNamespace,
        EdmTypes types,
        IReadOnlyDictionary<Type, EdmEntitySet> sets,
        Func<string, Type?> typeNamed)
    {
        _edm = edm;
        _container = container;
        _namespace = schemaNamespace;
        _types = types;
        _sets = sets;
        _typeNamed = typeNamed;
    }

    /// <summary>
    /// Gets why operations were left out of the model.
    /// </summary>
    internal IReadOnlyList<string> Warnings => _warnings;

    /// <summary>
    /// Adds the operations.
    /// </summary>
    /// <param name="operations">Core's operations.</param>
    /// <param name="entries">The entries of the operation table.</param>
    /// <returns>The operations added to the model.</returns>
    /// <exception cref="InvalidOperationException">
    /// An operation has the name of a type, of the entity container or, unbound, of an entity set, or two of its
    /// parameters have the same name.
    /// </exception>
    internal IReadOnlyList<ODataOperation> Add(IReadOnlyList<OperationBinding> operations, IReadOnlyList<OperationEntry> entries)
    {
        var byKey = new Dictionary<(string Name, Type? BoundType), OperationEntry>();
        foreach (var entry in entries)
        {
            byKey.TryAdd((entry.Name, entry.BoundType), entry);
        }

        _types.AddRecords(entries.SelectMany(e => e.Records));

        // Every type is mapped before any operation is named, so that a name is checked against every type. The types
        // of one operation are added only when all of them map, so one that is left out leaves no type behind.
        var described = new List<Described>();
        foreach (var operation in operations)
        {
            if (!byKey.TryGetValue((operation.Name, operation.BoundType), out var entry))
            {
                Leave(operation, "has no entry in the operation table");
                continue;
            }

            _types.Begin();
            var description = Describe(operation, entry);
            if (description is null)
            {
                _types.Rollback();
            }
            else
            {
                _types.Commit();
                described.Add(description);
            }
        }

        return [.. described.Select(Add)];
    }

    /// <summary>
    /// Gives the name of a parameter in camel case: its leading capitals in lower case, keeping the last one if a
    /// lower-case letter follows them (<c>MaxPrice</c> to <c>maxPrice</c>, <c>URLPath</c> to <c>urlPath</c>).
    /// </summary>
    private static string CamelCase(string name)
    {
        var capitals = 0;
        while (capitals < name.Length && char.IsAsciiLetterUpper(name[capitals]))
        {
            capitals++;
        }

        if (capitals > 1 && capitals < name.Length && char.IsAsciiLetterLower(name[capitals]))
        {
            capitals--;
        }

        return string.Concat(name[..capitals].ToLowerInvariant(), name.AsSpan(capitals));
    }

    private static string Name(OperationBinding operation)
        => operation.BoundType is { } bound ? $"{operation.Name} bound to {bound.Name}" : operation.Name;

    private static EdmCollectionTypeReference Collection(IEdmTypeReference element) => new(new EdmCollectionType(element));

    private Described? Describe(OperationBinding operation, OperationEntry entry)
    {
        EdmEntitySet? bound = null;
        if (operation.BoundType is { } boundType && !_sets.TryGetValue(boundType, out bound))
        {
            return Leave(operation, $"is bound to {boundType.Name}, which has no entity set");
        }

        // An entity can be hidden by its filters, so an entity result is nullable. The elements of a collection of
        // entities are nullable too, which leaves out the Nullable attribute that CSDL forbids on such a return type.
        IEdmTypeReference? returnType = null;
        EdmEntitySet? resultSet = null;
        if (operation.ResultEntityType is { } resultEntity)
        {
            if (!_sets.TryGetValue(resultEntity, out resultSet))
            {
                return Leave(operation, $"returns {resultEntity.Name}, which has no entity set");
            }

            var entity = new EdmEntityTypeReference(resultSet.EntityType, isNullable: true);
            returnType = operation.Shape == ResultShape.Entity ? entity : Collection(entity);
        }
        else if (operation.Shape == ResultShape.Value)
        {
            // The table tells the C# nullability of the result, which the CLR type of a reference type does not carry.
            var isNullable = entry.ResultIsNullable || Nullable.GetUnderlyingType(operation.ResultType) is not null;
            returnType = _types.Reference(operation.ResultType, isNullable);
            if (returnType is null)
            {
                return Leave(operation, $"returns {TypeNames.Of(operation.ResultType)}, which has no EDM type");
            }
        }

        var parameters = new List<(string Name, IEdmTypeReference Type)>();
        if (bound is not null)
        {
            var entity = new EdmEntityTypeReference(bound.EntityType, isNullable: false);
            parameters.Add((BindingParameter, operation.Binding == BindingKind.Collection ? Collection(entity) : entity));
        }

        foreach (var parameter in entry.Parameters)
        {
            var single = parameter.RecordType ?? parameter.ClrType;
            var type = parameter.IsCollection
                ? _types.Reference(single, isNullable: false) is { } element ? Collection(element) : null
                : _types.Reference(single, parameter.IsNullable);
            if (type is null)
            {
                return Leave(operation, $"has the parameter {parameter.Name} of type {TypeNames.Of(single)}, which has no EDM type");
            }

            var name = CamelCase(parameter.Name);
            if (parameters.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"The operation {Name(operation)} has two parameters named {name} in the OData model; parameter names must be unique.");
            }

            parameters.Add((name, type));
        }

        return new Described(operation, entry, bound, returnType, resultSet, parameters);
    }

    private ODataOperation Add(Described described)
    {
        var (operation, entry, bound, returnType, resultSet, parameters) = described;
        CheckName(operation);

        // A bound operation that returns entities of the bound type returns them from the binding's set; any other
        // entity result is written against the set of its type, which the import names for an unbound operation.
        var path = bound is not null && resultSet is not null && bound == resultSet ? new EdmPathExpression(BindingParameter) : null;
        EdmOperation edm = operation.Kind == OperationKind.Function
            ? new EdmFunction(_namespace, operation.Name, returnType, bound is not null, path, isComposable: operation.Shape == ResultShape.Query)
            : new EdmAction(_namespace, operation.Name, returnType, bound is not null, path);
        foreach (var (name, type) in parameters)
        {
            edm.AddParameter(name, type);
        }

        _edm.AddElement(edm);
        if (bound is not null)
        {
            return new ODataOperation(operation, entry, edm, null);
        }

        var entitySet = resultSet is null ? null : new EdmPathExpression(resultSet.Name);
        IEdmOperationImport import = edm is EdmFunction function
            ? _container.AddFunctionImport(operation.Name, function, entitySet, includeInServiceDocument: entry.Parameters.Count == 0)
            : _container.AddActionImport(operation.Name, (EdmAction)edm, entitySet);
        return new ODataOperation(operation, entry, edm, import);
    }

    private void CheckName(OperationBinding operation)
    {
        var name = operation.Name;
        if (_typeNamed(name) is { } type)
        {
            throw new InvalidOperationException(
                $"The operation {name} ({operation.OperationType.Name}) has the name of the type {type.Name} in the OData model; schema element names must be unique within the namespace.");
        }

        if (string.Equals(name, _container.Name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The operation {name} ({operation.OperationType.Name}) has the name of the EDM entity container; schema element names must be unique within the namespace.");
        }

        if (operation.BoundType is null && _container.FindEntitySet(name) is not null)
        {
            throw new InvalidOperationException(
                $"The unbound operation {name} ({operation.OperationType.Name}) has the name of the entity set {name}; the names in the entity container must be unique.");
        }
    }

    private Described? Leave(OperationBinding operation, string reason)
    {
        _warnings.Add($"Operation {Name(operation)} {reason}; it is left out.");
        return null;
    }

    private sealed record Described(
        OperationBinding Operation,
        OperationEntry Entry,
        EdmEntitySet? Bound,
        IEdmTypeReference? ReturnType,
        EdmEntitySet? ResultSet,
        IReadOnlyList<(string Name, IEdmTypeReference Type)> Parameters);
}

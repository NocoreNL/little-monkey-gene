using static LittleMonkeyGene.GraphQLSchemaModel;

namespace LittleMonkeyGene;

/// <content>
/// The operations of a <see cref="GraphQLSchemaModel"/>: each of Core's operations paired with its entry in the
/// operation table, named by its binding, with its arguments, its result type and the records and enums they use.
/// </content>
internal sealed partial class GraphQLSchemaBuilder
{
    private readonly Dictionary<Type, RecordEntry> _recordEntries = [];
    private readonly Dictionary<Type, RecordModel> _records = [];
    private readonly HashSet<Type> _outputRecords = [];
    private readonly HashSet<Type> _inputRecords = [];
    private readonly HashSet<string> _operationScalars = new(StringComparer.Ordinal);
    private IReadOnlyList<GraphQLSchemaModel.OperationModel> _operations = [];

    /// <summary>
    /// Gets the operations built by <see cref="Build"/>, with the records and scalars they use.
    /// </summary>
    internal BuiltOperations Operations => new(_operations, [.. _records.Values], _operationScalars);

    /// <summary>
    /// Gives the name of an operation in messages: its name, and the type it is bound to.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The name, such as <c>Discontinue bound to Product</c>.</returns>
    private static string Describe(OperationBinding operation)
        => operation.BoundType is { } bound ? $"{operation.Name} bound to {bound.Name}" : operation.Name;

    private static string FieldNameOf(OperationBinding operation, Entity? bound)
    {
        var name = GraphQLNames.ToCamelCase(operation.Name);
        return operation.Binding switch
        {
            BindingKind.Entity => name + bound!.TypeName,
            BindingKind.Collection when !name.EndsWith(bound!.Set.Name, StringComparison.OrdinalIgnoreCase) => name + bound.Set.Name,
            _ => name,
        };
    }

    private static void CheckArguments(OperationBinding operation, Entity? bound, IReadOnlyList<OperationArgument> arguments)
    {
        // A function's composable result takes the list field's arguments beside the parameters.
        var listArguments = operation.Shape == ResultShape.Query
            ? new[] { GraphQLArguments.Where, GraphQLArguments.Order, GraphQLArguments.First, GraphQLArguments.After }
            : [];
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in arguments)
        {
            var prefix = $"The parameter '{argument.MemberName}' of operation {Describe(operation)} has the field name '{argument.FieldName}'";
            if (operation.Binding == BindingKind.Entity && bound!.Keys.FirstOrDefault(k => k.FieldName == argument.FieldName) is { } key)
            {
                throw new InvalidOperationException(
                    $"{prefix}, which the key property '{key.Name}' of {bound.TypeName} takes; rename the parameter.");
            }

            if (operation.Kind == OperationKind.Action && operation.Binding == BindingKind.Entity && bound!.HasConcurrency
                && argument.FieldName == GraphQLNames.ConcurrencyToken)
            {
                throw new InvalidOperationException(
                    $"{prefix}, which the concurrency token of {bound.TypeName} takes; rename the parameter.");
            }

            if (listArguments.Contains(argument.FieldName, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{prefix}, which the argument '{argument.FieldName}' of its connection takes; rename the parameter.");
            }

            if (!fields.Add(argument.FieldName))
            {
                throw new InvalidOperationException(
                    $"{prefix}, which another of its parameters has too; rename one of them.");
            }
        }
    }

    private static void CheckRecordFields(Type record, IEnumerable<(string Field, string Member)> fields)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (field, member) in fields)
        {
            AddField(seen, record.Name, member, field);
        }
    }

    private IReadOnlyList<GraphQLSchemaModel.OperationModel> BuildOperations(
        IReadOnlyList<Entity> entities,
        IReadOnlyList<OperationBinding> operations,
        IReadOnlyList<OperationEntry>? entries)
    {
        // Without an operation table the context has no operations.
        if (entries is null)
        {
            return _operations;
        }

        var byKey = new Dictionary<(string Name, Type? BoundType), OperationEntry>();
        foreach (var entry in entries)
        {
            byKey.TryAdd((entry.Name, entry.BoundType), entry);
            foreach (var record in entry.Records)
            {
                _recordEntries.TryAdd(record.ClrType, record);
            }
        }

        var byClrType = entities.ToDictionary(e => e.ClrType);
        var built = new List<GraphQLSchemaModel.OperationModel>();
        foreach (var operation in operations)
        {
            if (!byKey.TryGetValue((operation.Name, operation.BoundType), out var entry))
            {
                Warn($"Operation {Describe(operation)} has no entry in the operation table; it is left out.");
                continue;
            }

            Entity? bound = null;
            if (operation.BoundType is { } boundType && !byClrType.TryGetValue(boundType, out bound))
            {
                Warn($"Operation {Describe(operation)} is bound to {boundType.Name}, which is not in the GraphQL schema; it is left out.");
                continue;
            }

            // Its field would be a root field, which a type reached only through navigations has none of.
            if (bound is { NestedOnly: true })
            {
                Warn($"Operation {operation.Name} is bound to {bound.TypeName}, which is reachable only through navigations; it is left out.");
                continue;
            }

            Entity? resultEntity = null;
            if (operation.ResultEntityType is { } resultType && !byClrType.TryGetValue(resultType, out resultEntity))
            {
                Warn($"Operation {Describe(operation)} returns {resultType.Name}, which is not in the GraphQL schema; it is left out.");
                continue;
            }

            built.Add(BuildOperation(operation, entry, bound, resultEntity));
        }

        _operations = built;
        return built;
    }

    private GraphQLSchemaModel.OperationModel BuildOperation(OperationBinding operation, OperationEntry entry, Entity? bound, Entity? resultEntity)
    {
        var fieldName = FieldNameOf(operation, bound);
        if (!GraphQLNames.IsValid(fieldName))
        {
            throw new InvalidOperationException(
                $"The operation {Describe(operation)} has the field name '{fieldName}', which is not a GraphQL name; rename the operation.");
        }

        var arguments = entry.Parameters
            .Select(p => new OperationArgument(
                GraphQLNames.ToCamelCase(p.Name),
                p.Name,
                Value(p.ClrType, p.IsNullable, p.IsCollection, p.RecordType, input: true, $"parameter '{p.Name}' of operation {Describe(operation)}")))
            .ToList();
        CheckArguments(operation, bound, arguments);

        // Every root field is nullable, so that a failed operation is null with its error instead of nulling the other
        // root fields; the C# nullability of a value applies below the field (list elements, record members).
        ValueModel? value = null;
        var result = operation.Shape switch
        {
            ResultShape.Query => resultEntity!.ConnectionTypeName,
            ResultShape.Entity => resultEntity!.TypeName,
            ResultShape.EntityList => $"[{resultEntity!.TypeName}!]",
            ResultShape.None => "Boolean",
            _ => null,
        };
        if (result is null)
        {
            value = ResultValue(operation);
            result = value.TypeReference;
        }

        var takesInput = operation.Kind == OperationKind.Action && (arguments.Count > 0 || operation.Binding == BindingKind.Entity);
        var inputTypeName = takesInput ? string.Concat(char.ToUpperInvariant(fieldName[0]).ToString(), fieldName.AsSpan(1), "Input") : null;
        return new GraphQLSchemaModel.OperationModel(operation, entry, fieldName, bound, resultEntity, arguments, inputTypeName, result, value);
    }

    private ValueModel ResultValue(OperationBinding operation)
    {
        const bool nullable = true;
        var where = $"result of operation {Describe(operation)}";
        var type = Nullable.GetUnderlyingType(operation.ResultType) ?? operation.ResultType;
        if (_recordEntries.ContainsKey(type) || type.IsEnum || GraphQLScalars.Of(type) is not null)
        {
            return Value(type, nullable, isCollection: false, _recordEntries.ContainsKey(type) ? type : null, input: false, where);
        }

        if (KnownCollections.ElementOf(type) is { } element)
        {
            var single = Nullable.GetUnderlyingType(element) ?? element;
            var record = _recordEntries.ContainsKey(single) ? single : null;
            return Value(single, nullable, isCollection: true, record, input: false, where) with
            {
                ElementIsNullable = Nullable.GetUnderlyingType(element) is not null,
            };
        }

        throw new InvalidOperationException(
            $"The {where} has type {TypeNames.Of(operation.ResultType)}, which has no GraphQL scalar, enum or record type.");
    }

    private ValueModel Value(Type clrType, bool isNullable, bool isCollection, Type? recordType, bool input, string where)
    {
        if (recordType is not null)
        {
            var record = Record(recordType, input, where);
            return new ValueModel(recordType, isNullable, isCollection, false, input ? record.InputTypeName : record.TypeName, null, record);
        }

        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type.IsEnum)
        {
            var (enumType, problem) = _rules.Enum(type);
            return enumType is null
                ? throw new InvalidOperationException($"The {where} has type {type.Name}, {problem}.")
                : new ValueModel(type, isNullable, isCollection, false, enumType.Name, enumType, null);
        }

        if (GraphQLScalars.Of(type) is not { } scalar)
        {
            throw new InvalidOperationException(
                $"The {where} has type {TypeNames.Of(type)}, which has no GraphQL scalar, enum or record type.");
        }

        _operationScalars.Add(scalar.Name);
        return new ValueModel(type, isNullable, isCollection, false, scalar.Name, null, null);
    }

    private RecordModel Record(Type clrType, bool input, string where)
    {
        if (!_records.TryGetValue(clrType, out var record))
        {
            if (!_recordEntries.TryGetValue(clrType, out var entry))
            {
                throw new InvalidOperationException(
                    $"The {where} has the record type {TypeNames.Of(clrType)}, which the operation table does not describe.");
            }

            // The input type's name is made from the CLR name, which must be a GraphQL name itself.
            if (clrType.IsGenericType || !GraphQLNames.IsValid(clrType.Name))
            {
                throw new InvalidOperationException(
                    $"The {where} has the record type {TypeNames.Of(clrType)}, whose CLR name {clrType.Name} is not a GraphQL name; use a non-generic record with a GraphQL name.");
            }

            record = new RecordModel(entry);
            _records.Add(clrType, record);
        }

        // Each role is built once; a record that contains itself meets its own model while it is being built.
        if (input && _inputRecords.Add(clrType))
        {
            ReserveTypeName(record.InputTypeName, $"the input type of record {clrType.Name}", "the record");
            var fields = record.Entry.Members
                .Select(m => new OperationArgument(
                    GraphQLNames.ToCamelCase(m.Name),
                    m.Name,
                    Value(m.ClrType, m.IsNullable, m.IsCollection, m.RecordType, input: true, $"member '{m.Name}' of record {clrType.Name}")))
                .ToList();
            CheckRecordFields(clrType, fields.Select(f => (f.FieldName, f.MemberName)));
            record.SetInputFields(fields);
        }
        else if (!input && _outputRecords.Add(clrType))
        {
            ReserveTypeName(clrType, new TypeOwner($"the object type of record {clrType.Name}", "the record"));
            var fields = record.Entry.Members
                .Select((m, i) => new RecordField(
                    GraphQLNames.ToCamelCase(m.Name),
                    i,
                    Value(m.ClrType, m.IsNullable, m.IsCollection, m.RecordType, input: false, $"member '{m.Name}' of record {clrType.Name}")))
                .ToList();
            CheckRecordFields(clrType, fields.Select((f, i) => (f.FieldName, record.Entry.Members[i].Name)));
            record.SetFields(fields);
        }

        return record;
    }

    private void ReserveInputTypeNames(IReadOnlyList<GraphQLSchemaModel.OperationModel> operations)
    {
        foreach (var operation in operations.Where(o => o.InputTypeName is not null))
        {
            ReserveTypeName(operation.InputTypeName!, $"the input type of operation {Describe(operation.Core)}", "the operation");
        }
    }

    /// <summary>
    /// What owns a root field, named in the message when two root fields collide.
    /// </summary>
    /// <param name="Name">The owner as the message names it.</param>
    /// <param name="IsOperation">Whether the owner is an operation rather than an entity set.</param>
    private sealed record Owner(string Name, bool IsOperation)
    {
        /// <summary>
        /// Gives the owner of an entity set's root fields.
        /// </summary>
        /// <param name="entity">The entity type of the set.</param>
        /// <returns>The owner.</returns>
        internal static Owner Of(Entity entity) => new($"entity set '{entity.Set.Name}'", false);

        /// <summary>
        /// Gives the owner of an operation's root field.
        /// </summary>
        /// <param name="operation">The operation.</param>
        /// <returns>The owner.</returns>
        internal static Owner Of(GraphQLSchemaModel.OperationModel operation) => new($"operation {Describe(operation.Core)} ({operation.Core.OperationType.Name})", true);
    }
}

using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace LittleMonkeyGene.Generators;

/// <summary>
/// Writes the neutral entity entries of one marked context and the registration of its entity table: one closed generic
/// entry per entity set, property and navigation, built from compiler-written lambdas, from which every adapter builds
/// its descriptors without reflection and the hook table takes its sets and navigations.
/// </summary>
internal static class TableEmitter
{
    private const string Indent = "            ";
    private const string EntityIndent = "                ";

    /// <summary>
    /// Writes the statement that registers the entity table, inside the body of <c>Add{Context}Api</c>. The table
    /// reads the entries of <c>Sets()</c>, which <see cref="AppendSets"/> writes.
    /// </summary>
    /// <param name="source">The source to append to.</param>
    /// <param name="context">The context, whose entities the table describes.</param>
    internal static void AppendRegistration(StringBuilder source, ContextModel context)
    {
        // TryAdd keeps the first table when the API is registered twice, as every adapter's registration does. The sets
        // are built on first use, so a second registration costs one delegate.
        source.Append(Indent).Append(SourceText.TryAdd).Append(".TryAddSingleton(\n")
            .Append(Indent).Append("    services,\n")
            .Append(Indent).Append("    new ").Append(SourceText.Core).Append(".EntityTable<").Append(context.Type).Append(">(Sets));\n");
    }

    /// <summary>
    /// Writes the private method <c>Sets()</c>, which lists one entry per entity set of the context with its properties
    /// and navigations. The entity table and <c>BuildModel</c> both read it, so the sets and navigations of the two
    /// cannot disagree; each call builds new entries, so the two share no instance.
    /// </summary>
    /// <param name="source">The source to append to.</param>
    /// <param name="context">The context, whose entities the entries describe.</param>
    internal static void AppendSets(StringBuilder source, ContextModel context)
    {
        source.Append("\n        /// <summary>\n")
            .Append("        /// Lists the entity sets of the context with their properties and navigations, for the entity table and the\n")
            .Append("        /// hook table alike. Each call builds new entries.\n")
            .Append("        /// </summary>\n")
            .Append("        /// <returns>The entries of the entity sets.</returns>\n")
            .Append("        private static global::System.Collections.Generic.IReadOnlyList<").Append(SourceText.Core).Append(".EntitySetEntry> Sets() =>\n")
            .Append(Indent).Append("[\n");
        foreach (var entity in context.Entities)
        {
            AppendEntity(source, entity);
        }

        source.Append(Indent).Append("];\n");
    }

    /// <summary>
    /// Writes the statement that registers the operation table, inside the body of <c>Add{Context}Api</c>: per
    /// operation its parameters, the records they and the result refer to, and a typed factory for its arguments.
    /// Entity types are left out of the records, and so is every record reached only through one.
    /// </summary>
    /// <param name="source">The source to append to.</param>
    /// <param name="contextType">The fully qualified name of the context.</param>
    /// <param name="operations">The operations of the context.</param>
    /// <param name="entities">The entities the context exposes.</param>
    internal static void AppendOperations(StringBuilder source, string contextType, EquatableArray<OperationModel> operations, EquatableArray<EntityModel> entities)
    {
        var entityTypes = new HashSet<string>(entities.Select(static e => e.Type), StringComparer.Ordinal);
        source.Append(Indent).Append(SourceText.TryAdd).Append(".TryAddSingleton(\n")
            .Append(Indent).Append("    services,\n")
            .Append(Indent).Append("    new ").Append(SourceText.Core).Append(".OperationTable<").Append(contextType).Append(">(static () =>\n")
            .Append(Indent).Append("    [");
        var any = false;
        foreach (var operation in operations)
        {
            source.Append(any ? string.Empty : "\n");
            any = true;
            AppendOperation(source, operation, entityTypes);
        }

        source.Append(any ? Indent + "    ]));\n" : "]));\n");
    }

    private static void AppendOperation(StringBuilder source, OperationModel operation, HashSet<string> entityTypes)
    {
        var parameters = operation.Parameters.Select(p =>
            $"new {SourceText.Core}.ParameterEntry({SymbolDisplay.FormatLiteral(p.Name, quote: true)}, typeof({p.ClrType}), {Bool(p.IsNullable)}, {Bool(p.IsCollection)}, {TypeOf(p.RecordType)})");
        var records = Reachable(operation, entityTypes).Select(r =>
        {
            var members = string.Join(", ", r.Members.Select(m =>
                $"new {SourceText.Core}.RecordMember<{r.Type}>({SymbolDisplay.FormatLiteral(m.Name, quote: true)}, typeof({m.ClrType}), {Bool(m.IsNullable)}, {Bool(m.IsCollection)}, {TypeOf(m.RecordType)}, static r => r.{SourceText.Identifier(m.Name)})"));
            var create = r.IsInput && r.CanCreate ? Factory(r.Type, r.Members) : "null";
            return $"new {SourceText.Core}.RecordEntry<{r.Type}>([{members}], {create})";
        });
        var createArgs = operation.ArgsType == SourceText.Core + ".NoArgs"
            ? "static v => " + SourceText.Core + ".NoArgs.Value"
            : Factory(operation.ArgsType, operation.Parameters);

        source.Append(EntityIndent).Append("new ").Append(SourceText.Core).Append(".OperationEntry<").Append(operation.ArgsType).Append(">(\n")
            .Append(EntityIndent).Append("    ").Append(SymbolDisplay.FormatLiteral(operation.Name, quote: true)).Append(",\n")
            .Append(EntityIndent).Append("    typeof(").Append(operation.Type).Append("),\n")
            .Append(EntityIndent).Append("    ").Append(TypeOf(operation.BoundType)).Append(",\n");
        AppendList(source, parameters);
        source.Append(",\n");
        AppendList(source, records);
        source.Append(",\n").Append(EntityIndent).Append("    ").Append(Bool(operation.ResultIsNullable))
            .Append(",\n").Append(EntityIndent).Append("    ").Append(createArgs).Append("),\n");
    }

    /// <summary>
    /// Lists the records the operation's parameters and result reach without passing through an entity type.
    /// </summary>
    private static IEnumerable<RecordModel> Reachable(OperationModel operation, HashSet<string> entityTypes)
    {
        var byType = operation.Records.ToDictionary(static r => r.Type, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<RecordModel>(operation.Records.Where(static r => r.IsRoot));
        while (pending.Count > 0)
        {
            var record = pending.Pop();
            if (entityTypes.Contains(record.Type) || !reached.Add(record.Type))
            {
                continue;
            }

            foreach (var member in record.Members)
            {
                if (member.RecordType is { } nested && byType.TryGetValue(nested, out var next))
                {
                    pending.Push(next);
                }
            }
        }

        return operation.Records.Where(r => reached.Contains(r.Type));
    }

    /// <summary>
    /// Writes the factory that builds a record from its values by member name: its constructor takes the members it
    /// has parameters for, an object initializer sets the others. The core checks the non-nullable members first, so
    /// a missing nullable member is read as <see langword="null"/>. The factory is wrapped in
    /// <c>OperationArgumentException.Guard</c>, so that an <see cref="System.ArgumentException"/> the constructor or an
    /// initialized property throws reaches the client as a bad argument with its message; reading the values only
    /// casts, which throws no <see cref="System.ArgumentException"/>.
    /// </summary>
    private static string Factory(string type, EquatableArray<ParameterModel> members)
    {
        var values = members.Select(static (m, i) => (Member: m, Value: Value(m, "value" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToList();
        var arguments = values.Where(static m => m.Member.InConstructor).Select(static m => m.Value).ToList();
        var initializers = values.Where(static m => !m.Member.InConstructor).Select(static m => SourceText.Identifier(m.Member.Name) + " = " + m.Value).ToList();
        var create = "new " + type + (arguments.Count > 0 || initializers.Count == 0 ? "(" + string.Join(", ", arguments) + ")" : string.Empty);
        return SourceText.Core + ".OperationArgumentException.Guard<" + type + ">(static v => " + create
            + (initializers.Count == 0 ? string.Empty : " { " + string.Join(", ", initializers) + " }") + ")";
    }

    /// <summary>
    /// Writes the expression that reads one member's value: a cast for a scalar or a record, a copy into the declared
    /// collection type for a collection, which arrives as any sequence of its elements.
    /// </summary>
    /// <param name="member">The member.</param>
    /// <param name="variable">A name for the value, unique within the factory, for a nullable member.</param>
    private static string Value(ParameterModel member, string variable)
    {
        var key = SymbolDisplay.FormatLiteral(member.Name, quote: true);
        var copy = "[.. global::System.Linq.Enumerable.Cast<" + member.ElementType + ">(";
        return (member.IsNullable, member.IsCollection) switch
        {
            (false, false) => "(" + member.DeclaredType + ")v[" + key + "]!",
            (false, true) => copy + "(global::System.Collections.IEnumerable)v[" + key + "]!)]",
            (true, false) => "(v.TryGetValue(" + key + ", out var " + variable + ") ? (" + member.DeclaredType + ")" + variable + " : null)",
            (true, true) => "(v.TryGetValue(" + key + ", out var " + variable + ") && " + variable + " is global::System.Collections.IEnumerable "
                + variable + "Items ? " + copy + variable + "Items)] : null)",
        };
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string TypeOf(string? type) => type is null ? "null" : "typeof(" + type + ")";

    private static void AppendEntity(StringBuilder source, EntityModel entity)
    {
        // An entity type generated code cannot construct gets neither the template nor the factory; each adapter
        // decides what that means for it (OData refuses inserts, GraphQL leaves the set out of the schema).
        var create = entity.NotCreatableBecause is null
            ? "static () => new " + entity.Type + "(),\n" + EntityIndent + "    static () => new " + entity.Type + "(),"
            : "null, // Not creatable: " + entity.NotCreatableBecause + "\n" + EntityIndent + "    null, // Not creatable: " + entity.NotCreatableBecause;
        var properties = entity.Properties.Select(p =>
        {
            var member = "e." + SourceText.Identifier(p.Name);
            return $"new {SourceText.Core}.PropertyEntry<{entity.Type}, {p.TypeFullName}>({SymbolDisplay.FormatLiteral(p.Name, quote: true)}, static e => {member}, static e => {member}, "
                + (p.CanWrite ? $"static (e, v) => {member} = v" : "null") + ")";
        });
        var navigations = entity.Navigations.Select(n =>
        {
            var member = "e." + SourceText.Identifier(n.Name);
            return $"new {SourceText.Core}.{(n.IsCollection ? "CollectionEntry" : "ReferenceEntry")}<{entity.Type}, {n.Target}>({SymbolDisplay.FormatLiteral(n.Name, quote: true)}, static e => {member}, static e => {member})";
        });

        source.Append(EntityIndent).Append("new ").Append(SourceText.Core).Append(".EntitySetEntry<").Append(entity.Type).Append(">(\n")
            .Append(EntityIndent).Append("    ").Append(SymbolDisplay.FormatLiteral(entity.SetName, quote: true)).Append(",\n")
            .Append(EntityIndent).Append("    ").Append(create).Append('\n');
        AppendList(source, properties);
        source.Append(",\n");
        AppendList(source, navigations);
        source.Append("),\n");
    }

    /// <summary>
    /// Writes a collection expression, one item per line, or <c>[]</c> if it is empty.
    /// </summary>
    private static void AppendList(StringBuilder source, IEnumerable<string> items)
    {
        source.Append(EntityIndent).Append("    [");
        var any = false;
        foreach (var item in items)
        {
            source.Append(any ? string.Empty : "\n").Append(EntityIndent).Append("        ").Append(item).Append(",\n");
            any = true;
        }

        source.Append(any ? EntityIndent + "    ]" : "]");
    }
}
